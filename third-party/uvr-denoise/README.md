# UVR Denoise-Debleed

Model: `denoisedebleed.ckpt`, Mel-Band RoFormer by Gabox
https://huggingface.co/GaboxR67/MelBandRoformers (commit 7860d31d8cc1c73b46c1cbdc2b497210c97478ae,
`melbandroformers/instrumental/denoisedebleed.ckpt`, SHA-256
91aa7a546ed2e93482e4629c982d35b0d258bb3de6eeab497fd91658cc86c7fd). The model repository states no license.

Model code: `models/bs_roformer/mel_band_roformer.py` and `attend.py` from ZFTurbo's
Music-Source-Separation-Training, commit 3a551edad007107767d44e55f1bed6e292350235, MIT (license in this
directory). The installer changes two imports: `Attend` is loaded from the same directory, and librosa's mel
filter bank is replaced by `tools/uvr-denoise/mel_filters.py`, a copy of the same Slaney formula.

Conversion (install time only): PyTorch CPU (BSD-3-Clause), einops, rotary-embedding-torch, beartype, onnx and
onnxscript in a temporary venv, deleted after `tools/uvr-denoise/export_onnx.py` has written `uvr.onnx`.
The converted model is made on the user's machine from the original checkpoint and is not redistributed.

Runtime: OpenVINO (Apache-2.0) and NumPy (BSD-3-Clause), installed into `.tools/uvr-denoise/venv` by
`tools/install-uvr-denoise.py`; ONNX Runtime (MIT) is used instead when installed there.
