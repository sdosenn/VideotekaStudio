#!/usr/bin/env python3
"""Install the pinned NNEDI3 Vulkan plugin locally (Linux x86-64)."""
import hashlib
import io
from pathlib import Path
import urllib.request
import zipfile

root = Path(__file__).resolve().parent.parent / '.tools' / 'qtgmc-gpu'
url = 'https://files.pythonhosted.org/packages/05/a4/2134ad8f09e7a4865efd93c3bf5817c426d401902102c582755c80408f64/vapoursynth_nnedi3vk-1.0-py3-none-manylinux_2_34_x86_64.whl'
with urllib.request.urlopen(url, timeout=120) as response:
    data = response.read()
if hashlib.sha256(data).hexdigest() != '634e7036cf45d91145312c42815ffdb11bda10f503cc702dfd718d4221ff52f9':
    raise RuntimeError('NNEDI3 Vulkan wheel SHA-256 mismatch')
with zipfile.ZipFile(io.BytesIO(data)) as archive:
    for name in archive.namelist():
        if name.endswith('/'):
            continue
        relative = Path(name)
        if relative.is_absolute() or '..' in relative.parts:
            raise RuntimeError('Unsafe archive entry')
        if name.endswith(('.so', '.bin')) or '.so.' in name or 'license' in name.lower() or name.endswith('METADATA'):
            target = root / name
            target.parent.mkdir(parents=True, exist_ok=True)
            temporary = target.with_name(target.name + '.new')
            temporary.write_bytes(archive.read(name))
            temporary.replace(target)
            print(target, flush=True)
print('Installed NNEDI3 Vulkan 1.0 (GPL-3.0), no system packages changed.')
