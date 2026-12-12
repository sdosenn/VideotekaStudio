"""UVR Denoise-Debleed (Mel-Band RoFormer by Gabox) as a streaming filter.

Reads 44.1 kHz stereo float32 PCM on stdin and writes the cleaned audio in the same format on stdout.
Chunking, overlap and edge fades follow ZFTurbo's demix (chunk 485100, overlap 2, fade chunk/10),
done incrementally so hours of tape never have to fit in memory.
Progress goes to stderr as "progress <input seconds>"; "device <name>" is printed once the model is ready.
"""
import argparse
import os
import sys
from pathlib import Path

import numpy as np
import torch

RATE = 44100
CHUNK = 485100
STEP = CHUNK // 2
FADE = CHUNK // 10
BORDER = CHUNK - STEP
# Largest attention matrix built at once (bytes).
ATTENTION_BYTES = 256 << 20

CONFIG = dict(
    dim=384, depth=6, stereo=True, num_stems=1, time_transformer_depth=1, freq_transformer_depth=1,
    num_bands=60, dim_head=64, heads=8, attn_dropout=0, ff_dropout=0, flash_attn=True, dim_freqs_in=1025,
    sample_rate=RATE, stft_n_fft=2048, stft_hop_length=441, stft_win_length=2048, stft_normalized=False,
    mask_estimator_depth=2, multi_stft_resolution_loss_weight=1.0,
    multi_stft_resolutions_window_sizes=(4096, 2048, 1024, 512, 256), multi_stft_hop_size=147,
    multi_stft_normalized=False)


def sliced_attention(flash_attn):
    """Attention in batch slices outside CUDA. Intel GPUs have no flash kernel, so PyTorch builds the whole
    attention matrix: 60 bands x 8 heads x 1101^2 frames per chunk, several GB on an 8 GB card that the
    desktop shares. The overflow is paged to system RAM and the GPU stalls on it, freezing the desktop."""
    def attend(self, q, k, v):
        if q.is_cuda:
            return flash_attn(self, q, k, v)
        size = q.shape[1] * q.shape[2] * k.shape[2] * q.element_size()
        step = max(1, ATTENTION_BYTES // max(1, size))
        if step >= q.shape[0]:
            return flash_attn(self, q, k, v)
        return torch.cat([flash_attn(self, q[i:i + step], k[i:i + step], v[i:i + step])
                          for i in range(0, q.shape[0], step)])
    return attend


def load_model(root, device_name):
    sys.path[:0] = [str(Path(__file__).resolve().parent), str(root / 'model')]
    import attend
    attend.Attend.flash_attn = sliced_attention(attend.Attend.flash_attn)
    from mel_band_roformer_patched import MelBandRoformer
    model = MelBandRoformer(**CONFIG)
    state = torch.load(root / 'denoisedebleed.ckpt', map_location='cpu', weights_only=False)
    state = state.get('state_dict', state.get('state', state)) if isinstance(state, dict) else state
    model.load_state_dict(state)
    if device_name == 'auto':
        device_name = 'xpu' if hasattr(torch, 'xpu') and torch.xpu.is_available() else 'cpu'
    device = torch.device(device_name)
    return model.to(device).eval(), device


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
    def __init__(self, model, device, output, precision):
        self.model, self.device, self.output = model, device, output
        self.autocast = precision == 'fp16' and device.type != 'cpu'
        self.input = np.zeros((2, 0), dtype=np.float32)   # padded input from position self.position
        self.result = np.zeros((2, CHUNK), dtype=np.float32)
        self.counter = np.zeros(CHUNK, dtype=np.float32)
        self.position = 0          # padded sample index where the buffers start
        self.length = 0            # unpadded input samples read so far
        self.padded = None         # whether the start was reflect-padded by BORDER
        self.written = 0
        self.first = True

    def run(self, part):
        with torch.inference_mode(), torch.autocast(self.device.type, dtype=torch.float16, enabled=self.autocast):
            x = torch.from_numpy(np.ascontiguousarray(part))[None].to(self.device)
            y = self.model(x)
        # istft may return a few samples less than the chunk.
        y = y.float()[0].cpu().numpy()[:, :CHUNK]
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
    parser.add_argument('--root', required=True, help='.tools/uvr-denoise directory')
    parser.add_argument('--device', default='auto', help='auto, xpu or cpu')
    parser.add_argument('--precision', default='fp16', choices=['fp16', 'fp32'])
    args = parser.parse_args()
    torch.set_num_threads(max(1, os.cpu_count() or 1))
    model, device = load_model(Path(args.root), args.device)
    print('device', device.type, flush=True, file=sys.stderr)
    stdin, stdout = sys.stdin.buffer, sys.stdout.buffer
    stream = Stream(model, device, stdout, args.precision)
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
