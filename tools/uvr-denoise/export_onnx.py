"""Convert the UVR Denoise-Debleed checkpoint to ONNX once, at install time (PyTorch is needed only here).

The network goes in without STFT/iSTFT, which the runtime does in NumPy: real STFT in, complex band masks out.
Usage: export_onnx.py <.tools/uvr-denoise>  ->  uvr.onnx and uvr.bands.npz in that folder.
"""
import sys
from pathlib import Path
import numpy as np
import torch
import torch.nn.functional as F
from einops import rearrange, pack, unpack

root = Path(sys.argv[1]); out = root / 'uvr.onnx'
sys.path[:0] = [str(Path(__file__).resolve().parent), str(root / 'model')]
import attend

# Largest attention matrix computed at once: keeps GPU memory bounded (an 8 GB Arc stalls the desktop when it overflows).
ATTENTION_BYTES = 64 << 20
def sliced(self, q, k, v):
    # Plain SDPA in fixed batch slices: bounded memory on every runtime, no CUDA kernel switches.
    size = q.shape[1] * q.shape[2] * k.shape[2] * 4
    step = max(1, ATTENTION_BYTES // max(1, size))
    return torch.cat([F.scaled_dot_product_attention(q[i:i + step], k[i:i + step], v[i:i + step])
                      for i in range(0, q.shape[0], step)])
attend.Attend.flash_attn = sliced
import mel_band_roformer_patched as roformer
from mel_band_roformer_patched import MelBandRoformer

# WebGPU shaders take at most 16 buffers: no 60-way Split/Concat. Slice bands one by one, join in groups of 8.
def cat_tree(parts, dim):
    while len(parts) > 1:
        parts = [torch.cat(parts[i:i + 8], dim=dim) if len(parts[i:i + 8]) > 1 else parts[i] for i in range(0, len(parts), 8)]
    return parts[0]

def band_split_forward(self, x):
    outs, start = [], 0
    for size, to_feature in zip(self.dim_inputs, self.to_features):
        outs.append(to_feature(x[..., start:start + size]).unsqueeze(-2))
        start += size
    return cat_tree(outs, -2)

def mask_estimator_forward(self, x):
    return cat_tree([mlp(x[..., i, :]) for i, mlp in enumerate(self.to_freqs)], -1)

roformer.BandSplit.forward = band_split_forward
roformer.MaskEstimator.forward = mask_estimator_forward
RATE, CHUNK = 44100, 485100
CONFIG = dict(
    dim=384, depth=6, stereo=True, num_stems=1, time_transformer_depth=1, freq_transformer_depth=1,
    num_bands=60, dim_head=64, heads=8, attn_dropout=0, ff_dropout=0, flash_attn=True, dim_freqs_in=1025,
    sample_rate=RATE, stft_n_fft=2048, stft_hop_length=441, stft_win_length=2048, stft_normalized=False,
    mask_estimator_depth=2, multi_stft_resolution_loss_weight=1.0,
    multi_stft_resolutions_window_sizes=(4096, 2048, 1024, 512, 256), multi_stft_hop_size=147,
    multi_stft_normalized=False)
model = MelBandRoformer(**CONFIG)
state = torch.load(root / 'denoisedebleed.ckpt', map_location='cpu', weights_only=False)
state = state.get('state_dict', state.get('state', state)) if isinstance(state, dict) else state
model.load_state_dict(state); model.eval()

class Core(torch.nn.Module):
    def __init__(self, m):
        super().__init__(); self.m = m
    def forward(self, stft):                      # (1, 2050, frames, 2): 'b (f s) t c'
        m = self.m
        x = stft[:, m.freq_indices]
        x = rearrange(x, 'b f t c -> b t (f c)')
        x = m.band_split(x)
        for time_transformer, freq_transformer in m.layers:
            x = rearrange(x, 'b t f d -> b f t d'); x, ps = pack([x], '* t d')
            x = time_transformer(x); x, = unpack(x, ps, '* t d')
            x = rearrange(x, 'b f t d -> b t f d'); x, ps = pack([x], '* f d')
            x = freq_transformer(x); x, = unpack(x, ps, '* f d')
        mask = m.mask_estimators[0](x)
        return rearrange(mask, 'b t (f c) -> b f t c', c=2)

core = Core(model).eval()
frames = CHUNK // 441 + 1
example = torch.randn(1, 2050, frames, 2)
with torch.inference_mode():
    torch.onnx.export(core, (example,), str(out), input_names=['stft'], output_names=['mask'],
                      opset_version=18, dynamo=False, do_constant_folding=True)
np.savez(root / 'uvr.bands.npz', freq_indices=model.freq_indices.numpy(), num_bands_per_freq=model.num_bands_per_freq.numpy())
print('exported', out)
