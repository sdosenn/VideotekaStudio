#!/usr/bin/env python3
"""Install pinned project-local Vulkan inference runtime and Real-ESRGAN model."""
import hashlib
import io
from pathlib import Path
import urllib.request
import zipfile
import runpy
import sys

root = Path(__file__).resolve().parent.parent / '.tools'
def fetch(url, digest=None):
    print('Downloading ' + url, flush=True)
    with urllib.request.urlopen(url, timeout=120) as response:
        data = response.read()
    if digest and hashlib.sha256(data).hexdigest() != digest:
        raise RuntimeError('SHA-256 mismatch: ' + url)
    return data

def save(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_name(path.name + '.new')
    temporary.write_bytes(data)
    temporary.replace(path)

wheel = fetch('https://files.pythonhosted.org/packages/6b/a0/d3285b537f9bfa961a164324ca44452f55d636fa8e3a46dfdf7c7f640a56/vapoursynth_mlrt_ncnn-17.0-py3-none-manylinux_2_35_x86_64.whl',
              '52c5ab4d899b2cfb58598be33595de5e32e27c0bf63db793bc2e8dc23c0916c7')
with zipfile.ZipFile(io.BytesIO(wheel)) as archive:
    for name in archive.namelist():
        if name.endswith('/'):
            continue
        print(name, flush=True)
        # Keep the wheel's native library layout intact for its relative RPATH.
        if name.endswith('.so') or '.so.' in name:
            save(root / 'ai-upscale' / 'runtime' / name, archive.read(name))
        elif 'license' in name.lower() or name.endswith('METADATA'):
            save(root / 'licenses' / 'vsncnn' / Path(name).name, archive.read(name))
model = fetch('https://huggingface.co/Heliosoph/realesrgan-onnx/resolve/main/realesr-general-x4v3.onnx',
              '09b757accd747d7e423c1d352b3e8f23e77cc5742d04bae958d4eb8082b76fa4')
save(root / 'ai-upscale' / 'models' / 'realesr-general-x4v3.onnx', model)
save(root / 'licenses' / 'realesrgan' / 'LICENSE.md', fetch('https://huggingface.co/Heliosoph/realesrgan-onnx/resolve/main/LICENSE.md'))
for obsolete in ['libvsncnn.so', 'libgomp-d46f9225.so.1.0.0']:
    (root / 'ai-upscale' / 'runtime' / obsolete).unlink(missing_ok=True)
print('Installed Vulkan inference runtime and Real-ESRGAN General model locally.', flush=True)
if '--vulkan-only' not in sys.argv:
    runpy.run_path(str(Path(__file__).with_name('install-ai-openvino.py')), run_name='__main__')
