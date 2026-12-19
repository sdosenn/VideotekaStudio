"""UVR Denoise-Debleed (Mel-Band RoFormer by Gabox) as a streaming filter, without PyTorch.

The network runs from uvr.onnx (made once by export_onnx.py) on OpenVINO (Intel GPU, any x86 CPU) or
ONNX Runtime (its execution providers cover other GPUs); STFT/iSTFT run in NumPy with torch.stft's maths.
Reads 44.1 kHz stereo float32 PCM on stdin and writes the cleaned audio in the same format on stdout.
Chunking, overlap and edge fades follow ZFTurbo's demix (chunk 485100, overlap 2, fade chunk/10),
done incrementally so hours of tape never have to fit in memory.
Progress goes to stderr as "progress <input seconds>"; "device gpu|cpu <engine>" is printed once the model is ready.
"""
import argparse
import os
import sys
from pathlib import Path

import numpy as np

RATE = 44100
CHUNK = 485100
STEP = CHUNK // 2
FADE = CHUNK // 10
BORDER = CHUNK - STEP
N_FFT, HOP = 2048, 441
WINDOW = (0.5 - 0.5 * np.cos(2 * np.pi * np.arange(N_FFT) / N_FFT)).astype(np.float32)   # periodic Hann


def stft(audio):
    """torch.stft(center=True, pad_mode='reflect', onesided, not normalized): (channels, 1025, frames) complex."""
    padded = np.pad(audio, ((0, 0), (N_FFT // 2, N_FFT // 2)), mode='reflect')
    frames = 1 + (padded.shape[1] - N_FFT) // HOP
    index = np.arange(N_FFT)[None, :] + HOP * np.arange(frames)[:, None]
    return np.fft.rfft(padded[:, index] * WINDOW, axis=-1).transpose(0, 2, 1)


def istft(spectrum):
    """torch.istft with the same settings: overlap-add divided by the summed squared window."""
    frames = spectrum.shape[-1]
    pieces = np.fft.irfft(spectrum.transpose(0, 2, 1), n=N_FFT, axis=-1) * WINDOW
    length = N_FFT + HOP * (frames - 1)
    out = np.zeros((spectrum.shape[0], length))
    envelope = np.zeros(length)
    for i in range(frames):
        out[:, i * HOP:i * HOP + N_FFT] += pieces[:, i]
        envelope[i * HOP:i * HOP + N_FFT] += WINDOW.astype(np.float64) ** 2
    out = out / np.where(envelope > 1e-11, envelope, 1)
    return out[:, N_FFT // 2:N_FFT // 2 + HOP * (frames - 1)].astype(np.float32)


def best_backend(gpu=None):
    """The fastest engine installed for the export GPU (intel, nvidia, amd; None: any GPU).

    Intel: OpenVINO on the GPU. NVIDIA: ONNX Runtime TensorRT/CUDA. AMD: ONNX Runtime MIGraphX (ROCm), else
    OpenVINO on the CPU: DirectML runs this model slower than the CPU, even on an Arc A750.
    Without an engine for that GPU, the CPU, so no other GPU is used."""
    if gpu is not None:
        providers = {'intel': [], 'nvidia': ['TensorrtExecutionProvider', 'CUDAExecutionProvider'],
                     'amd': ['MIGraphXExecutionProvider']}[gpu]
        try:
            import openvino as ov
            if gpu == 'intel' and any(device.startswith('GPU') for device in ov.Core().available_devices):
                return 'ov:GPU'
        except ImportError:
            ov = None
        try:
            import onnxruntime as ort
            for provider in providers:
                if provider in ort.get_available_providers():
                    return 'ort:' + provider
        except ImportError:
            if ov is None:
                raise
        return 'ov:CPU' if ov is not None else 'ort:CPUExecutionProvider'
    try:
        import openvino as ov
        if any(device.startswith('GPU') for device in ov.Core().available_devices):
            return 'ov:GPU'
    except ImportError:
        ov = None
    try:
        import onnxruntime as ort
        for provider in ('TensorrtExecutionProvider', 'CUDAExecutionProvider', 'MIGraphXExecutionProvider',
                         'DmlExecutionProvider', 'CoreMLExecutionProvider'):
            if provider in ort.get_available_providers():
                return 'ort:' + provider
    except ImportError:
        if ov is None:
            raise
    return 'ov:CPU' if ov is not None else 'ort:CPUExecutionProvider'


class Model:
    def __init__(self, root, backend):
        # backend: 'ort:<ExecutionProvider>' (ONNX Runtime) or 'ov:<device>' (OpenVINO, e.g. ov:GPU).
        kind, _, device = backend.partition(':')
        if kind == 'ov':
            import openvino as ov
            precision = 'f32' if device == 'CPU' else 'f16'
            core = ov.Core()
            core.set_property({'CACHE_DIR': str(root / 'ov-cache')})
            compiled = core.compile_model(str(root / 'uvr.onnx'), device, {'INFERENCE_PRECISION_HINT': precision})
            request = compiled.create_infer_request()
            self.name = f"{'cpu' if device == 'CPU' else 'gpu'} OpenVINO {device} {precision}"
            self.infer = lambda real: request.infer({0: real})[compiled.output(0)]
        else:
            import onnxruntime as ort
            options = ort.SessionOptions()
            options.intra_op_num_threads = os.cpu_count() or 1
            session = ort.InferenceSession(str(root / 'uvr.onnx'), options, providers=[device or 'CPUExecutionProvider', 'CPUExecutionProvider'])
            provider = session.get_providers()[0]
            self.name = f"{'cpu' if provider == 'CPUExecutionProvider' else 'gpu'} ONNX Runtime {provider}"
            self.infer = lambda real: session.run(None, {'stft': real})[0]
        bands = np.load(root / 'uvr.bands.npz')
        self.freq_indices = bands['freq_indices']
        self.denominator = np.repeat(bands['num_bands_per_freq'], 2).astype(np.float32)[:, None]

    def __call__(self, audio):
        spectrum = stft(audio)                                            # (2, 1025, t)
        packed = spectrum.transpose(1, 0, 2).reshape(-1, spectrum.shape[-1])   # '(f s) t'
        real = np.stack([packed.real, packed.imag], axis=-1)[None].astype(np.float32)
        mask = self.infer(real)[0]                                        # (band frequencies, t, 2)
        summed = np.zeros(packed.shape, dtype=np.complex64)
        np.add.at(summed, self.freq_indices, mask[..., 0] + 1j * mask[..., 1])
        packed = packed * (summed / np.maximum(self.denominator, 1e-8))
        spectrum = packed.reshape(-1, 2, packed.shape[-1]).transpose(1, 0, 2).copy()
        spectrum[:, 0] = 0                                                # zero_dc
        return istft(spectrum)


def window(first, last):
    result = np.ones(CHUNK, dtype=np.float32)
    if not first:
        result[:FADE] = np.linspace(0, 1, FADE, dtype=np.float32)
    if not last:
        result[-FADE:] = np.linspace(1, 0, FADE, dtype=np.float32)
    return result


def pad_reflect(part, size):
    """Pad a short last part to a whole chunk the same way demix does."""
    missing = size - part.shape[1]
    if missing <= 0:
        return part
    mode = 'reflect' if part.shape[1] > size // 2 else 'constant'
    return np.pad(part, ((0, 0), (0, missing)), mode=mode)


class Stream:
    def __init__(self, model, output):
        self.model, self.output = model, output
        self.input = np.zeros((2, 0), dtype=np.float32)   # padded input from position self.position
        self.result = np.zeros((2, CHUNK), dtype=np.float32)
        self.counter = np.zeros(CHUNK, dtype=np.float32)
        self.position = 0          # padded sample index where the buffers start
        self.length = 0            # unpadded input samples read so far
        self.padded = None         # whether the start was reflect-padded by BORDER
        self.written = 0
        self.first = True

    def run(self, part):
        y = self.model(part)[:, :CHUNK]
        return np.pad(y, ((0, 0), (0, CHUNK - y.shape[1])))

    def chunk(self, last):
        part = pad_reflect(self.input[:, :CHUNK], CHUNK)
        weights = window(self.first, last)
        self.result += self.run(part) * weights
        self.counter += weights
        self.first = False
        done = CHUNK if last else STEP
        self.emit(self.result[:, :done] / np.maximum(self.counter[:done], 1e-8))
        self.result = np.concatenate([self.result[:, done:], np.zeros((2, done), np.float32)], axis=1)
        self.counter = np.concatenate([self.counter[done:], np.zeros(done, np.float32)])
        self.input = self.input[:, STEP:]
        self.position += STEP

    def emit(self, samples):
        # Drop the start padding and anything past the real input.
        start = self.position
        skip = max(0, (BORDER if self.padded else 0) - start)
        end = min(samples.shape[1], (BORDER if self.padded else 0) + self.length - start)
        if end > skip:
            data = samples[:, skip:end]
            self.output.write(np.ascontiguousarray(data.T).astype('<f4').tobytes())
            self.written += data.shape[1]

    def feed(self, samples):
        self.length += samples.shape[1]
        self.input = np.concatenate([self.input, samples], axis=1)
        if self.padded is None:
            if self.input.shape[1] <= BORDER:
                return
            self.padded = True
            self.input = np.concatenate([self.input[:, 1:BORDER + 1][:, ::-1], self.input], axis=1)
        while self.input.shape[1] >= CHUNK + STEP:
            self.chunk(last=False)

    def finish(self):
        if self.length == 0:
            return
        if self.padded is None:
            self.padded = self.length > 2 * BORDER
            if self.padded:
                self.input = np.concatenate([self.input[:, 1:BORDER + 1][:, ::-1], self.input], axis=1)
        if self.padded:
            tail = min(BORDER, self.input.shape[1] - 1)
            self.input = np.concatenate([self.input, self.input[:, -tail - 1:-1][:, ::-1]], axis=1)
        while True:
            last = self.input.shape[1] <= CHUNK
            self.chunk(last=last)
            if last:
                break


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--root', required=True, help='folder with uvr.onnx and uvr.bands.npz')
    parser.add_argument('--backend', default='auto', help="auto, ov:<device> (OpenVINO) or ort:<provider> (ONNX Runtime)")
    parser.add_argument('--gpu', choices=['intel', 'nvidia', 'amd'], help='the export GPU, for --backend auto')
    args = parser.parse_args()
    model = Model(Path(args.root), best_backend(args.gpu) if args.backend == 'auto' else args.backend)
    print('device', model.name, flush=True, file=sys.stderr)
    stdin, stdout = sys.stdin.buffer, sys.stdout.buffer
    stream = Stream(model, stdout)
    block = STEP * 8
    pending = b''
    while True:
        data = stdin.read(block)
        if not data:
            break
        data = pending + data
        usable = len(data) // 8 * 8
        pending = data[usable:]
        samples = np.frombuffer(data[:usable], dtype='<f4').reshape(-1, 2).T.copy()
        stream.feed(samples)
        stdout.flush()
        print('progress', f'{stream.length / RATE:.3f}', flush=True, file=sys.stderr)
    stream.finish()
    stdout.flush()
    print('progress', f'{stream.length / RATE:.3f}', flush=True, file=sys.stderr)


if __name__ == '__main__':
    main()
