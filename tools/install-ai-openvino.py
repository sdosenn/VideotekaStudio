#!/usr/bin/env python3
"""Install a pinned, project-local OpenVINO inference runtime for Intel GPUs."""
import hashlib
import io
from pathlib import Path
import urllib.request
import zipfile
import sys

root = Path(__file__).resolve().parent.parent / '.tools' / 'ai-upscale' / 'openvino'
if '--licenses-only' not in sys.argv:
    url = 'https://files.pythonhosted.org/packages/38/0c/a2666eaf78e10cf97d6a0707ba87e8d1a78044f3f31f88788836dfc6c87f/vapoursynth_mlrt_ov-17.0-py3-none-manylinux_2_27_x86_64.manylinux_2_28_x86_64.whl'
    with urllib.request.urlopen(url, timeout=120) as response:
        data = response.read()
    if hashlib.sha256(data).hexdigest() != '7b3041abd1de06aeed49d0ece7e1e688b9c3ef2df3667b58f76b150b3466561c':
        raise RuntimeError('OpenVINO wheel SHA-256 mismatch')
    with zipfile.ZipFile(io.BytesIO(data)) as archive:
        for name in archive.namelist():
            relative = Path(name)
            if relative.is_absolute() or '..' in relative.parts:
                raise RuntimeError('Unsafe archive entry')
            if name.endswith('/'):
                continue
            target = root / relative
            target.parent.mkdir(parents=True, exist_ok=True)
            temporary = target.with_name(target.name + '.new')
            temporary.write_bytes(archive.read(name))
            temporary.replace(target)
            print(name, flush=True)
for name, url in [
    ('LICENSE-OpenVINO', 'https://raw.githubusercontent.com/openvinotoolkit/openvino/master/LICENSE'),
    ('LICENSE-oneTBB', 'https://raw.githubusercontent.com/uxlfoundation/oneTBB/master/LICENSE.txt'),
]:
    with urllib.request.urlopen(url, timeout=60) as response:
        license_data = response.read()
    target = root / 'licenses' / name
    target.parent.mkdir(parents=True, exist_ok=True)
    target.write_bytes(license_data)
print('Updated OpenVINO runtime licenses.' if '--licenses-only' in sys.argv else 'Installed vs-mlrt OpenVINO 17.0 locally. No system packages changed.')
