#!/usr/bin/env python3
"""Install UVR Denoise-Debleed (Mel-Band RoFormer by Gabox) locally, without PyTorch at run time.

1. Downloads the pinned model checkpoint and ZFTurbo's MelBandRoformer source.
2. Converts the network to ONNX once, in a temporary venv with CPU PyTorch (removed afterwards,
   together with the checkpoint unless --keep-checkpoint).
3. Creates .tools/uvr-denoise/venv with NumPy and the engine for --gpu: OpenVINO for Intel (GPU) and
   AMD (CPU; DirectML is slower here), ONNX Runtime with CUDA for NVIDIA.
No system packages are changed. A release runs this with its own Python and --root in the user's data
folder, when an export first needs UVR (the model has no license, so it cannot be bundled).
"""
import argparse
import hashlib
import shutil
import subprocess
import sys
import urllib.request
from pathlib import Path

scripts = Path(__file__).resolve().parent / 'uvr-denoise'
parser = argparse.ArgumentParser()
parser.add_argument('--gpu', choices=['intel', 'nvidia', 'amd'], default='intel')
parser.add_argument('--keep-checkpoint', action='store_true')
parser.add_argument('--root', type=Path, default=Path(__file__).resolve().parent.parent / '.tools' / 'uvr-denoise')
args = parser.parse_args()
root = args.root.resolve()
venv = root / 'venv'
export_venv = root / 'export-venv'
keep_checkpoint = args.keep_checkpoint

MODEL_URL = ('https://huggingface.co/GaboxR67/MelBandRoformers/resolve/7860d31d8cc1c73b46c1cbdc2b497210c97478ae/'
             'melbandroformers/instrumental/denoisedebleed.ckpt')
MODEL_SHA256 = '91aa7a546ed2e93482e4629c982d35b0d258bb3de6eeab497fd91658cc86c7fd'
SOURCE_COMMIT = '3a551edad007107767d44e55f1bed6e292350235'
SOURCES = {
    'mel_band_roformer.py': 'a28fce62020faad6461176660e012cf5799ae8a26c76fe4b2bc636f5b44b9fc5',
    'attend.py': 'c7abbc40a3fd20ff7f6001fa9f8ee9ad5df6452272712a5e719b8f8468bf2223',
}
EXPORT_PACKAGES = [['torch==2.15.0', '--index-url', 'https://download.pytorch.org/whl/cpu'],
                   ['numpy', 'einops', 'rotary-embedding-torch', 'beartype', 'packaging', 'onnx', 'onnxscript']]
RUNTIME_PACKAGES = {
    'intel': ['numpy', 'openvino'],
    'nvidia': ['numpy', 'onnxruntime-gpu[cuda,cudnn]'],
    # DirectML runs this model slower than OpenVINO on the CPU (measured on a Radeon 740M and an Arc A750).
    'amd': ['numpy', 'openvino'],
}[args.gpu]
# Written into the runtime venv; a venv with another engine (or the old PyTorch XPU one) is rebuilt.
ENGINE = '2:' + ' '.join(RUNTIME_PACKAGES)


def download(url, target, sha256=None):
    target.parent.mkdir(parents=True, exist_ok=True)
    if target.exists() and sha256 and hashlib.sha256(target.read_bytes()).hexdigest() == sha256:
        return
    temporary = target.with_name(target.name + '.part')
    digest = hashlib.sha256()
    with urllib.request.urlopen(url, timeout=120) as response, open(temporary, 'wb') as output:
        total = int(response.headers.get('Content-Length') or 0)
        done = 0
        while chunk := response.read(1 << 20):
            output.write(chunk)
            digest.update(chunk)
            done += len(chunk)
            if total > 50 << 20:
                print(f'\r{target.name}: {done >> 20} / {total >> 20} MB', end='', flush=True)
    if total > 50 << 20:
        print()
    if sha256 and digest.hexdigest() != sha256:
        temporary.unlink()
        raise RuntimeError(f'{target.name} SHA-256 mismatch')
    temporary.replace(target)


def python(environment):
    return environment / ('Scripts/python.exe' if sys.platform == 'win32' else 'bin/python')


def create(environment, packages):
    subprocess.check_call([sys.executable, '-m', 'venv', str(environment)])
    pip = [str(python(environment)), '-m', 'pip', 'install', '--disable-pip-version-check']
    for group in packages:
        subprocess.check_call(pip + group)


model = root / 'uvr.onnx'
if not model.exists() or not (root / 'uvr.bands.npz').exists():
    base = f'https://raw.githubusercontent.com/ZFTurbo/Music-Source-Separation-Training/{SOURCE_COMMIT}'
    for name, sha256 in SOURCES.items():
        download(f'{base}/models/bs_roformer/{name}', root / 'model' / name, sha256)
    download(f'{base}/LICENSE', root / 'licenses' / 'Music-Source-Separation-Training-LICENSE')
    # librosa is only used for its mel filter bank; tools/uvr-denoise/mel_filters.py provides that instead.
    source = root / 'model' / 'mel_band_roformer.py'
    text = source.read_text()
    text = text.replace('from models.bs_roformer.attend import Attend', 'from attend import Attend')
    text = text.replace('from librosa import filters', 'from mel_filters import filters')
    (root / 'model' / 'mel_band_roformer_patched.py').write_text(text)
    download(MODEL_URL, root / 'denoisedebleed.ckpt', MODEL_SHA256)

    print('Converting the model to ONNX (temporary CPU PyTorch)...', flush=True)
    shutil.rmtree(export_venv, ignore_errors=True)
    create(export_venv, EXPORT_PACKAGES)
    try:
        subprocess.check_call([str(python(export_venv)), str(scripts / 'export_onnx.py'), str(root)])
    finally:
        shutil.rmtree(export_venv, ignore_errors=True)
    shutil.rmtree(root / 'ov-cache', ignore_errors=True)

installed = (venv / 'engine').read_text().strip() if (venv / 'engine').exists() else None
if installed != ENGINE:
    print('Installing the runtime...', flush=True)
    shutil.rmtree(venv, ignore_errors=True)
    create(venv, [RUNTIME_PACKAGES])
    (venv / 'engine').write_text(ENGINE + '\n')

# Left over by the PyTorch XPU runtime, or only needed for the conversion.
for leftover in ['lib', 'downloads']:
    shutil.rmtree(root / leftover, ignore_errors=True)
if not keep_checkpoint:
    (root / 'denoisedebleed.ckpt').unlink(missing_ok=True)
print('Installed UVR Denoise-Debleed (Mel-Band RoFormer by Gabox) with', RUNTIME_PACKAGES[-1], 'under', root)
