#!/usr/bin/env python3
"""Build a release archive: the self-contained app with the portable tools beside it.

    python3 tools/package-release.py --version 1.1.0 [--tools-dir .tools-portable] [--out dist]

Needs the .NET SDK and tools from `tools/setup.py --portable --tools-dir <dir>`.
Windows gives a .zip, Linux a .tar.gz; unpack anywhere and run VideotekaStudio.App.
"""
import argparse
import fnmatch
import os
import shutil
import subprocess
import sys
import tarfile
from pathlib import Path

PROJECT = Path(__file__).resolve().parent.parent
WINDOWS = sys.platform == 'win32'
RID = 'win-x64' if WINDOWS else 'linux-x64'
TOOL_FOLDERS = ['vs', 'vapoursynth', 'python', 'qtgmc-gpu', 'qsvencc', 'nvencc', 'vceencc', 'ffmpeg', 'licenses']
# Encoder files the app never uses, loaded only for other options (checked against the executables' imports):
# the preview window, AI filters (OpenVINO, ONNX Runtime, NVIDIA VFX/NGX/optical flow), libplacebo, subtitles,
# VMAF/SSIMULACRA metrics and --vpp-nnedi weights. Export uses plain encoding, --vpp-overlay and --audio-copy.
ENCODER_EXTRAS = ['HWEncVppPreview*', 'openvino*', 'tbb*', 'onnxruntime*', 'DirectML*', 'nvVFX*', 'NVVideoEffects*',
                  'NVCVImage*', 'nvngx_*', 'NVEncNVSDKNGX*', 'NVEncNVOFFRUC*', 'NvOFFRUC*', 'libplacebo*', 'libass*',
                  'libvmaf*', 'libvship*', 'nnedi3_weights.bin']


def main():
    parser = argparse.ArgumentParser(description=__doc__.split('\n')[0])
    parser.add_argument('--version', required=True, help='e.g. 1.0.0-beta or v1.0.0-beta')
    parser.add_argument('--tools-dir', type=Path, default=PROJECT / '.tools-portable')
    parser.add_argument('--out', type=Path, default=PROJECT / 'dist')
    args = parser.parse_args()
    version = args.version.removeprefix('v')
    tools = args.tools_dir.resolve()
    if not (tools / 'vs').is_dir():
        raise SystemExit(f'{tools} has no portable tools: run tools/setup.py --portable --tools-dir {tools}')

    name = f'VideotekaStudio-{version}-{"windows" if WINDOWS else "linux"}-x64'
    stage = args.out.resolve() / name
    if stage.exists():
        shutil.rmtree(stage)
    subprocess.check_call(['dotnet', 'publish', str(PROJECT / 'VideotekaStudio.App' / 'VideotekaStudio.App.csproj'),
                           '-c', 'Release', '-r', RID, '--self-contained', 'true', '-p:DebugType=none',
                           f'-p:Version={version}', '-o', str(stage)])
    ignore = shutil.ignore_patterns('__pycache__', '*.pdb', '*.pyc')
    for folder in TOOL_FOLDERS:
        if (tools / folder).exists():
            shutil.copytree(tools / folder, stage / 'tools' / folder, symlinks=True, ignore=ignore)
    for folder in ('qsvencc', 'nvencc', 'vceencc'):
        for root, _, files in os.walk(stage / 'tools' / folder):
            for file in files:
                if any(fnmatch.fnmatch(file, pattern) for pattern in ENCODER_EXTRAS):
                    os.remove(os.path.join(root, file))
    # UVR is downloaded on first use (its model has no license): the installer and runner scripts ship.
    shutil.copy2(PROJECT / 'tools' / 'install-uvr-denoise.py', stage / 'tools' / 'install-uvr-denoise.py')
    shutil.copytree(PROJECT / 'tools' / 'uvr-denoise', stage / 'tools' / 'uvr-denoise', ignore=ignore)
    for item in ('LICENSE', 'README.md'):
        shutil.copy2(PROJECT / item, stage / item)
    shutil.copytree(PROJECT / 'third-party', stage / 'third-party', ignore=ignore)

    if WINDOWS:
        archive = Path(shutil.make_archive(str(stage), 'zip', stage.parent, name))
    else:
        archive = stage.with_name(name + '.tar.gz')
        with tarfile.open(archive, 'w:gz') as tar:
            tar.add(stage, arcname=name)   # keeps the executable bits
    print(f'{archive} ({archive.stat().st_size / 2**20:.0f} MB)')


if __name__ == '__main__':
    main()
