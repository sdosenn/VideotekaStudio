# UVR Denoise-Debleed

Model: `denoisedebleed.ckpt`, Mel-Band RoFormer by Gabox
https://huggingface.co/GaboxR67/MelBandRoformers (commit 7860d31d8cc1c73b46c1cbdc2b497210c97478ae,
`melbandroformers/instrumental/denoisedebleed.ckpt`, SHA-256
91aa7a546ed2e93482e4629c982d35b0d258bb3de6eeab497fd91658cc86c7fd). The model repository states no license.

Model code: `models/bs_roformer/mel_band_roformer.py` and `attend.py` from ZFTurbo's
Music-Source-Separation-Training, commit 3a551edad007107767d44e55f1bed6e292350235, MIT (license in this
directory). The installer changes two imports: `Attend` is loaded from the same directory, and librosa's mel
filter bank is replaced by `tools/uvr-denoise/mel_filters.py`, a copy of the same Slaney formula.

Runtime: PyTorch (BSD-3-Clause) with Intel XPU or CPU, einops, rotary-embedding-torch, beartype, numpy,
installed into `.tools/uvr-denoise/venv` by `tools/install-uvr-denoise.py`.

Level Zero loader: Arch Linux `level-zero-loader` 1.34.0-1 (https://github.com/oneapi-src/level-zero, MIT),
SHA-256 0cfa729a0612450aae9b690ed2e25b0d5cdf40a15e87cc0d395dc39987075674. Only `libze_loader.so*` is
extracted into `.tools/uvr-denoise/lib`, and only when the system has no loader. Its license is copied
to `.tools/uvr-denoise/licenses`.
