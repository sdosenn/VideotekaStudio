#!/usr/bin/env python3
"""Install the UVR Denoise-Debleed (Mel-Band RoFormer by Gabox) runtime locally (Linux x86-64).

Creates .tools/uvr-denoise with its own Python venv (PyTorch XPU for Intel Arc, or CPU with --cpu),
the pinned model checkpoint and ZFTurbo's MelBandRoformer source. No system packages are changed.
"""
import ctypes.util
import hashlib
import subprocess
import tarfile
import sys
import urllib.request
from pathlib import Path

project = Path(__file__).resolve().parent.parent
root = project / '.tools' / 'uvr-denoise'
venv = root / 'venv'
cpu = '--cpu' in sys.argv

MODEL_URL = ('https://huggingface.co/GaboxR67/MelBandRoformers/resolve/7860d31d8cc1c73b46c1cbdc2b497210c97478ae/'
             'melbandroformers/instrumental/denoisedebleed.ckpt')
MODEL_SHA256 = '91aa7a546ed2e93482e4629c982d35b0d258bb3de6eeab497fd91658cc86c7fd'
SOURCE_COMMIT = '3a551edad007107767d44e55f1bed6e292350235'
SOURCES = {
    'mel_band_roformer.py': 'a28fce62020faad6461176660e012cf5799ae8a26c76fe4b2bc636f5b44b9fc5',
    'attend.py': 'c7abbc40a3fd20ff7f6001fa9f8ee9ad5df6452272712a5e719b8f8468bf2223',
}
TORCH = ['torch==2.9.1', '--index-url', 'https://download.pytorch.org/whl/cpu'] if cpu else \
    ['torch==2.15.0', '--index-url', 'https://download.pytorch.org/whl/xpu']
PACKAGES = ['numpy', 'einops', 'rotary-embedding-torch', 'beartype', 'packaging']
# PyTorch XPU needs the Level Zero loader; intel-compute-runtime alone does not install it.
LEVEL_ZERO_URL = 'https://archive.archlinux.org/packages/l/level-zero-loader/level-zero-loader-1.34.0-1-x86_64.pkg.tar.zst'
LEVEL_ZERO_SHA256 = '0cfa729a0612450aae9b690ed2e25b0d5cdf40a15e87cc0d395dc39987075674'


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


if not (venv / 'bin' / 'python').exists():
    subprocess.check_call([sys.executable, '-m', 'venv', str(venv)])
pip = [str(venv / 'bin' / 'python'), '-m', 'pip', 'install', '--disable-pip-version-check']
subprocess.check_call(pip + TORCH)
subprocess.check_call(pip + PACKAGES)

base = f'https://raw.githubusercontent.com/ZFTurbo/Music-Source-Separation-Training/{SOURCE_COMMIT}'
for name, sha256 in SOURCES.items():
    download(f'{base}/models/bs_roformer/{name}', root / 'model' / name, sha256)
download(f'{base}/LICENSE', root / 'licenses' / 'Music-Source-Separation-Training-LICENSE')
# librosa is only used for its mel filter bank; uvr_denoise.py provides that instead.
source = root / 'model' / 'mel_band_roformer.py'
text = source.read_text()
text = text.replace('from models.bs_roformer.attend import Attend', 'from attend import Attend')
text = text.replace('from librosa import filters', 'from mel_filters import filters')
(root / 'model' / 'mel_band_roformer_patched.py').write_text(text)

if not cpu and not ctypes.util.find_library('ze_loader'):
    package = root / 'downloads' / Path(LEVEL_ZERO_URL).name
    download(LEVEL_ZERO_URL, package, LEVEL_ZERO_SHA256)
    (root / 'lib').mkdir(exist_ok=True)
    with tarfile.open(package, 'r:zst') as archive:
        for member in archive.getmembers():
            name = Path(member.name).name
            if name.startswith('libze_loader.so'):
                member.name = name
                archive.extract(member, root / 'lib', filter='data')
            elif member.name.endswith('licenses/level-zero-loader/LICENSE'):
                (root / 'licenses' / 'level-zero-loader-LICENSE').write_bytes(archive.extractfile(member).read())

download(MODEL_URL, root / 'denoisedebleed.ckpt', MODEL_SHA256)
print('Installed UVR Denoise-Debleed (Mel-Band RoFormer by Gabox) with PyTorch',
      'CPU' if cpu else 'XPU', 'under', root)
