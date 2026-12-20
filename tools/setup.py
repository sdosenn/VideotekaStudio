#!/usr/bin/env python3
"""Install everything Videoteka Studio needs into .tools (Linux or Windows, x86-64).

    python3 tools/setup.py [--gpu auto|intel|nvidia|amd] [--skip-uvr]
    python3 tools/setup.py --add-encoder intel|nvidia|amd   (only another GPU's encoder)
    python3 tools/setup.py --portable   (release build: tools/package-release.py)

Steps, all pinned by version and, for direct downloads, SHA-256:
  1. .tools/vs        Python venv with VapourSynth R82 and the plug-ins published as wheels
  2. .tools/vapoursynth/plugins   fmtconv, RemoveGrain, EEDI3m (+ thread-safe DFTTest, built locally)
  3. .tools/python    mvsfunc and FineSharp scripts
  4. .tools/qtgmc-gpu NNEDI3 Vulkan for GPU QTGMC (any Vulkan GPU)
  5. encoder for the GPU: QSVEncC (Intel), NVEncC (NVIDIA) or VCEEncC (AMD)
  6. FFmpeg on Windows (Linux uses the system ffmpeg)
  7. UVR Denoise-Debleed (tools/install-uvr-denoise.py), engine chosen for the GPU
  8. a check that every component loads
Re-running replaces the components; caches and UVR's converted model are kept.
--portable makes .tools movable to another computer: a standalone Python instead of the venv, all three
encoders, FFmpeg also on Linux, no UVR.
No system packages are changed. Needs Python 3.12+ and git; Linux also needs ffmpeg and ffprobe
(and g++ with FFTW for the thread-safe DFTTest; Windows downloads llvm-mingw for it).
"""
import argparse
import hashlib
import io
import json
import os
import platform
import shutil
import site
import subprocess
import sys
import tarfile
import tempfile
import urllib.request
import zipfile
from pathlib import Path

PROJECT = Path(__file__).resolve().parent.parent
TOOLS = PROJECT / '.tools'
WINDOWS = sys.platform == 'win32'
TARGET = 'win64' if WINDOWS else 'linux'
VENV = TOOLS / 'vs'
VENV_PYTHON = VENV / ('Scripts/python.exe' if WINDOWS else 'bin/python')
# --portable: python-build-standalone, which runs from any folder (a venv points at its base Python).
PORTABLE_PYTHON = {
    'linux': ('https://github.com/astral-sh/python-build-standalone/releases/download/20261215/'
              'cpython-3.13.18%2B20261215-x86_64-unknown-linux-gnu-install_only.tar.gz',
              'f047c0214cc4e037b2189b0d48be9e499bb51d8342fe981d4584b2e1414f9740'),
    'win64': ('https://github.com/astral-sh/python-build-standalone/releases/download/20261215/'
              'cpython-3.13.18%2B20261215-x86_64-pc-windows-msvc-install_only.tar.gz',
              '92289fa6f7d1a60d0f2d16518af4e18061a6a2f9408876ff8b74a7c7e87c212b'),
}
PLUGINS = TOOLS / 'vapoursynth' / 'plugins'
SCRIPTS = TOOLS / 'python'

# VapourSynth core and plug-ins published on PyPI for both systems.
WHEELS = ['vapoursynth==82', 'vapoursynth-bestsource==23', 'vapoursynth-mvtools==29', 'vapoursynth-znedi3==3.3',
          'vapoursynth-scenechange==0.5.1', 'vapoursynth-nnedi3vk==1.0', 'havsfunc==33', 'vsutil==0.8.0', 'numpy', 'py7zr']
DFTTEST = {
    'linux': ('https://github.com/RyougiKukoc/VapourSynth-DFTTest-api4/releases/download/v1.1/'
              'vapoursynth_dfttest-1.1-py3-none-manylinux_2_27_x86_64.whl',
              'b367518e01193d8e7feba3c71582ce5379942b29ebd8d5510e828e06268dca2f'),
    'win64': ('https://github.com/RyougiKukoc/VapourSynth-DFTTest-api4/releases/download/v1.1/'
              'vapoursynth_dfttest-1.1-py3-none-win_amd64.whl',
              '498020bb5139c075da4eb4731091d40441f7206c146d0a6468eac0fe55da7b2e'),
}
# Plug-ins without wheels, as listed in vsrepo's package database: url, {target file: (path in archive, sha256)}.
BUILD = 'https://github.com/Stefan-Olt/vs-plugin-build/releases/download/vsplugin'
NATIVE_PLUGINS = {
    'linux': [
        (f'{BUILD}/fmtconv/git-18a9cecb/linux-glibc-x86_64/2024-10-10T14.44.42%2B00.00Z/fmtconv-git-18a9cecb-linux-glibc-x86_64.zip',
         {'libfmtconv.so': ('libfmtconv.so', 'f2c7606362c9ff6d4dfab85ef3df67224d2f003c6888afa4532e806a4c62646c')}),
        (f'{BUILD}/com.vapoursynth.removegrainvs/git-89ca38a/linux-glibc-x86_64/2024-10-09T22.47.43%2B00.00Z/RemoveGrain-git-89ca38a-linux-glibc-x86_64.zip',
         {'libremovegrain.so': ('libremovegrain.so', '5f5ea8248e7752fc5964ac8cef87248d912d75fc046bdc15ce96e790281ef165')}),
        (f'{BUILD}/com.holywu.eedi3/r8/linux-glibc-x86_64/2026-01-15T20.47.25%2B00.00Z/EEDI3m-r8-linux-glibc-x86_64.zip',
         {'libeedi3m.so': ('libeedi3m.so', 'd8cdb86be7e77d9872fc19ee7468da18a72831adcdd743483fdc75a497564156')}),
    ],
    'win64': [
        ('https://github.com/EleonoreMizo/fmtconv/releases/download/r30/fmtconv-r30.zip',
         {'fmtconv.dll': ('win64/fmtconv.dll', 'ddbe77e0b09d745608202c9fbca2c70d0c26e0428b27b15b92dfd2cad87f1898')}),
        ('https://github.com/vapoursynth/vs-removegrain/releases/download/R1/removegrain-r1.7z',
         {'RemoveGrainVS.dll': ('win64/RemoveGrainVS.dll', 'eed537d5f0de88fc4d5acac1d3dde16b3c81524565fd1fe5e4322bd91117c3fe')}),
        ('https://github.com/HomeOfVapourSynthEvolution/VapourSynth-EEDI3/releases/download/r8/EEDI3-r8.7z',
         {'EEDI3m.dll': ('EEDI3m.dll', '8fc1a433112707164c1a87d2c9e78709822b7ca89325f0d691d36337f6bf9051')}),
    ],
}
MVSFUNC = ('https://api.github.com/repos/HomeOfVapourSynthEvolution/mvsfunc/zipball/865c7486ca860d323754ec4774bc4cca540a7076', {
    'mvsfunc/mvsfunc.py': ('HomeOfVapourSynthEvolution-mvsfunc-865c748/mvsfunc/mvsfunc.py', '1adeb385d19bac1f8c541b655d1f98a38e18c9a0065d4483c25184c22908a984'),
    'mvsfunc/__init__.py': ('HomeOfVapourSynthEvolution-mvsfunc-865c748/mvsfunc/__init__.py', 'a08e2bc2d1b255ffa373ef52a63506da6a926e72a4d115aaabe5e95272016d89'),
    'mvsfunc/_metadata.py': ('HomeOfVapourSynthEvolution-mvsfunc-865c748/mvsfunc/_metadata.py', '654d75ba830a969d5940e1d6a18a7801a0a8b9860fd9aa85688f954ee0d5bd53'),
})
FINESHARP = ('https://gist.githubusercontent.com/4re/8676fd350d4b5b223ab9/raw/f0660f143396a1b4aa0b19e1854b3cd68d4ed0ea/finesharp.py',
             'acb743fb355e590501f958ec89f63750e08b892778906a03bffbae0a9b7355be')
# rigaya's encoders: folder, Linux .deb, Windows .7z, executable inside each.
ENCODERS = {
    'intel': ('qsvencc',
              ('https://github.com/rigaya/QSVEnc/releases/download/8.33/qsvencc_8.33_amd64.deb',
               'e711d48cca8dec82a79df7f44d9bcfe41e9317cb6acb8883ee20d6753d6f174d', 'usr/bin/qsvencc'),
              ('https://github.com/rigaya/QSVEnc/releases/download/8.33/QSVEncC_8.33_x64.7z',
               '358dafb3188b712db9e58fb47cdf0dd75ebbdb1c08af3f19eb54157da9bbd9c7', 'QSVEncC64.exe')),
    'nvidia': ('nvencc',
               ('https://github.com/rigaya/NVEnc/releases/download/9.44/nvencc_9.44_amd64.deb',
                'a658e4ae60535b6d8cc1e430dd77f00e8ee071f72a13afc7b6c9f1fd6113ef2c', 'usr/bin/nvencc'),
               ('https://github.com/rigaya/NVEnc/releases/download/9.44/NVEncC_9.44_x64.7z',
                'c0624adae3e66229cc661ec3f8a6d381bf20b50e55aae41c616e596081792be2', 'NVEncC64.exe')),
    'amd': ('vceencc',
            ('https://github.com/rigaya/VCEEnc/releases/download/9.25/vceencc_9.25_amd64.deb',
             '5716a0d0c89ca1726a4cf8df69ee0f5176847d28cd63c21f13a199d9dece61c8', 'usr/bin/vceencc'),
            ('https://github.com/rigaya/VCEEnc/releases/download/9.25/VCEEncC_9.25_x64.7z',
             'a70054061ddf3c1e86d59851f3e965199a85adee96443f5f78fef8e3750bc1ef', 'VCEEncC64.exe')),
}
# The full build: essentials has no libsoxr, which UVR's 44.1 -> 48 kHz resampling uses.
FFMPEG_WINDOWS = ('https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-full_build.zip',
                  'f9a83be8f97b8989a223a15e4af234accd0842bacf7c126af5a3aae759785e48')
# --portable on Linux: BtbN's static FFmpeg 9.1 (PulseAudio, V4L2, VAAPI, soxr). The asset is rebuilt daily,
# so it is checked against the SHA-256 GitHub publishes for it.
FFMPEG_LINUX = ('BtbN/FFmpeg-Builds', 'latest', 'ffmpeg-n9.1-latest-linux64-gpl-9.1.tar.xz')
# Thread-safe DFTTest on Windows: the source and patch tools/install-dfttest-threadsafe.sh uses on Linux,
# compiled with llvm-mingw against the FFTW DLLs of the dfttest wheel.
DFTTEST_SOURCE = ('https://github.com/RyougiKukoc/VapourSynth-DFTTest-api4.git', 'v1.1', 'e11c7ea2564843b531f0ec366a6219b293ae7948')
LLVM_MINGW = ('https://github.com/mstorsjo/llvm-mingw/releases/download/20261215/llvm-mingw-20261215-ucrt-x86_64.zip',
              '3a8a99a53ba23f48e8f9c41214e3170a97aeb1b0b7d9dd2eb4e2c514669a2797')
FFTW_HEADER = ('https://raw.githubusercontent.com/FFTW/fftw3/fftw-3.3.10/api/fftw3.h',
               '0dd1b988b681d5797aaf10c2c57c107f7dca510695e4b94b3855eb52550d282c')
FFTW_DLLS = ['libfftw3f-3.dll', 'libfftw3f_threads-3.dll']
NAMESPACES = ['bs', 'mv', 'znedi3', 'scd', 'focus2', 'dfttest', 'fmtc', 'rgvs', 'eedi3m']


def step(text):
    print(f'\n== {text}', flush=True)


def fetch(url, sha256=None):
    with urllib.request.urlopen(url, timeout=300) as response:
        data = response.read()
    if sha256 and hashlib.sha256(data).hexdigest() != sha256:
        raise RuntimeError(f'SHA-256 mismatch: {url}')
    return data


def safe(name):
    path = Path(name)
    if path.is_absolute() or '..' in path.parts:
        raise RuntimeError(f'Unsafe archive entry: {name}')
    return name


def archive_files(data, url):
    """{name: bytes} of a .zip, .7z or .deb."""
    if url.endswith('.zip') or url.endswith('.whl') or '/zipball/' in url:
        with zipfile.ZipFile(io.BytesIO(data)) as archive:
            return {safe(name): archive.read(name) for name in archive.namelist() if not name.endswith('/')}
    if url.endswith('.7z'):
        with tempfile.TemporaryDirectory() as directory:
            # py7zr cannot decode BCJ2 (removegrain-r1.7z); Windows' own tar (libarchive) can.
            system_tar = Path(os.environ.get('SystemRoot', r'C:\Windows')) / 'System32' / 'tar.exe'
            if WINDOWS and system_tar.exists():
                packed = Path(directory) / 'archive.7z'
                packed.write_bytes(data)
                output = Path(directory) / 'out'
                output.mkdir()
                subprocess.check_call([str(system_tar), '-xf', str(packed), '-C', str(output)])
            else:
                import py7zr
                output = Path(directory)
                with py7zr.SevenZipFile(io.BytesIO(data)) as archive:
                    archive.extractall(directory)
            return {safe(str(path.relative_to(output)).replace('\\', '/')): path.read_bytes()
                    for path in output.rglob('*') if path.is_file()}
    if url.endswith('.deb'):
        # ar archive: find data.tar.* and read it.
        position = 8
        while position < len(data):
            name = data[position:position + 16].decode().strip().rstrip('/')
            size = int(data[position + 48:position + 58].decode().strip())
            body = data[position + 60:position + 60 + size]
            if name.startswith('data.tar'):
                with tarfile.open(fileobj=io.BytesIO(body), mode='r:*') as archive:
                    return {safe(member.name.lstrip('./')): archive.extractfile(member).read()
                            for member in archive.getmembers() if member.isfile()}
            position += 60 + size + size % 2
        raise RuntimeError(f'No data archive in {url}')
    raise RuntimeError(f'Unknown archive type: {url}')


def write(target, data, executable=False):
    target.parent.mkdir(parents=True, exist_ok=True)
    temporary = target.with_name(target.name + '.new')
    temporary.write_bytes(data)
    if executable:
        temporary.chmod(0o755)
    temporary.replace(target)


def detect_gpu():
    vendors = set()
    if WINDOWS:
        output = subprocess.run(['powershell', '-NoProfile', '-Command',
                                 'Get-CimInstance Win32_VideoController | Select-Object -ExpandProperty Name'],
                                capture_output=True, text=True).stdout.lower()
        vendors |= {vendor for vendor, words in [('nvidia', ['nvidia']), ('amd', ['amd', 'radeon']), ('intel', ['intel'])]
                    if any(word in output for word in words)}
    else:
        for path in Path('/sys/class/drm').glob('card*/device/vendor'):
            vendors.add({'0x10de': 'nvidia', '0x1002': 'amd', '0x8086': 'intel'}.get(path.read_text().strip(), ''))
    # A discrete NVIDIA card wins; an Intel GPU (Arc or iGPU with Quick Sync) beats an AMD iGPU.
    for vendor in ('nvidia', 'intel', 'amd'):
        if vendor in vendors:
            return vendor, sorted(v for v in vendors if v)
    return None, []


def site_packages():
    return next(VENV.glob('Lib/site-packages' if WINDOWS else 'lib/python3*/site-packages'))


def github_asset(repo, tag, name):
    """Download URL and GitHub's SHA-256 of a release asset."""
    request = urllib.request.Request(f'https://api.github.com/repos/{repo}/releases/tags/{tag}')
    if os.environ.get('GITHUB_TOKEN'):
        request.add_header('Authorization', 'Bearer ' + os.environ['GITHUB_TOKEN'])
    with urllib.request.urlopen(request, timeout=60) as response:
        asset = next(a for a in json.load(response)['assets'] if a['name'] == name)
    return asset['browser_download_url'], asset['digest'].removeprefix('sha256:')


# `vapoursynth config` on Linux: python-build-standalone's interpreter is linked statically, so VapourSynth
# finds no shared libpython beside it and writes nothing; its lib/libpython3.13.so.1.0 is named here instead.
# The app runs the same code when a release starts (ExportToolPaths.RegisterBundledPython).
VAPOURSYNTH_CONFIG = ("import pathlib, sys, sysconfig, vapoursynth._utils as u; "
                      "lib = pathlib.Path(sys.base_prefix, 'lib', sysconfig.get_config_var('INSTSONAME') or '-'); "
                      "u._find_python_symbol_path = (lambda: lib) if lib.is_file() else u._find_python_symbol_path; "
                      "u.vapoursynth_config()")


def install_portable_python():
    global VENV_PYTHON
    url, sha256 = PORTABLE_PYTHON[TARGET]
    with tempfile.TemporaryDirectory() as directory:
        with tarfile.open(fileobj=io.BytesIO(fetch(url, sha256))) as archive:
            archive.extractall(directory, filter='data')
        shutil.move(str(Path(directory) / 'python'), str(VENV))
    VENV_PYTHON = VENV / ('python.exe' if WINDOWS else 'bin/python3')


def install_venv(portable=False):
    step(('Portable Python 3.13, ' if portable else '') + 'VapourSynth R82 and wheel plug-ins → .tools/vs')
    if VENV.exists():
        shutil.rmtree(VENV)
    if portable:
        install_portable_python()
    else:
        subprocess.check_call([sys.executable, '-m', 'venv', str(VENV)])
    pip = [str(VENV_PYTHON), '-m', 'pip', 'install', '--disable-pip-version-check', '--quiet']
    subprocess.check_call(pip + ['--upgrade', 'pip'])
    subprocess.check_call(pip + WHEELS)
    url, sha256 = DFTTEST[TARGET]
    with tempfile.TemporaryDirectory() as directory:
        wheel = Path(directory) / url.rsplit('/', 1)[1]
        wheel.write_bytes(fetch(url, sha256))
        subprocess.check_call(pip + [str(wheel)])
    # Registers this Python for vspipe (an entry in the user's vapoursynth.toml). Windows finds the portable
    # Python by itself (python.exe beside Lib); on Linux the app registers it again where it is unpacked.
    if not (portable and WINDOWS):
        subprocess.check_call([str(VENV_PYTHON), '-c', VAPOURSYNTH_CONFIG] if not WINDOWS
                              else [str(VENV_PYTHON), '-m', 'vapoursynth', 'config'])
    site.addsitedir(str(site_packages()))   # py7zr for the Windows archives below


def install_native_plugins():
    step('fmtconv, RemoveGrain, EEDI3m → .tools/vapoursynth/plugins')
    if PLUGINS.exists():
        shutil.rmtree(PLUGINS)
    for url, files in NATIVE_PLUGINS[TARGET]:
        contents = archive_files(fetch(url), url)
        for target, (source, sha256) in files.items():
            data = contents[source]
            if hashlib.sha256(data).hexdigest() != sha256:
                raise RuntimeError(f'SHA-256 mismatch: {source} in {url}')
            write(PLUGINS / target, data)
            print(' ', target)


def install_scripts():
    step('mvsfunc and FineSharp → .tools/python')
    if SCRIPTS.exists():
        shutil.rmtree(SCRIPTS)
    url, files = MVSFUNC
    contents = archive_files(fetch(url), url)
    for target, (source, sha256) in files.items():
        if hashlib.sha256(contents[source]).hexdigest() != sha256:
            raise RuntimeError(f'SHA-256 mismatch: {source}')
        write(SCRIPTS / target, contents[source])
    write(SCRIPTS / 'finesharp.py', fetch(*FINESHARP))


def install_qtgmc_gpu():
    # The venv autoloads NNEDI3 Vulkan; the app also checks for this copy before enabling GPU QTGMC.
    step('NNEDI3 Vulkan → .tools/qtgmc-gpu')
    target = TOOLS / 'qtgmc-gpu' / 'vapoursynth' / 'plugins' / 'nnedi3vk'
    if target.exists():
        shutil.rmtree(target)
    shutil.copytree(site_packages() / 'vapoursynth' / 'plugins' / 'nnedi3vk', target)


def install_encoder(gpu):
    folder, linux, windows = ENCODERS[gpu]
    url, sha256, executable = windows if WINDOWS else linux
    step(f'{folder} → .tools/{folder}')
    contents = archive_files(fetch(url, sha256), url)
    root = TOOLS / folder
    if root.exists():
        shutil.rmtree(root)
    for name, data in contents.items():
        write(root / name, data, executable=name == executable)
    if not (root / executable).exists():
        raise RuntimeError(f'{executable} missing from {url}')
    return root / executable


def install_ffmpeg(portable=False):
    root = TOOLS / 'ffmpeg'
    if not WINDOWS and portable:
        step('FFmpeg 9.1 (static) → .tools/ffmpeg')
        url, sha256 = github_asset(*FFMPEG_LINUX)
        if root.exists():
            shutil.rmtree(root)
        with tarfile.open(fileobj=io.BytesIO(fetch(url, sha256)), mode='r:xz') as archive:
            for member in archive.getmembers():
                parts = Path(safe(member.name)).parts
                if member.isfile() and len(parts) >= 2 and (parts[1] == 'bin' or parts[-1] == 'LICENSE.txt'):
                    write(root / Path(*parts[1:]), archive.extractfile(member).read(), executable=parts[1] == 'bin')
        return str(root / 'bin' / 'ffmpeg')
    if not WINDOWS:
        for tool in ('ffmpeg', 'ffprobe'):
            if not shutil.which(tool):
                raise RuntimeError(f'{tool} not found: install FFmpeg with your package manager.')
        return 'ffmpeg'
    step('FFmpeg 9.1 → .tools/ffmpeg')
    # A release downloads UVR on first use, so it needs soxr too.
    url, sha256 = FFMPEG_WINDOWS
    contents = archive_files(fetch(url, sha256), url)
    if root.exists():
        shutil.rmtree(root)
    for name, data in contents.items():
        parts = Path(name).parts
        if len(parts) >= 2 and (parts[1] == 'bin' or parts[-1] == 'LICENSE'):
            write(root / Path(*parts[1:]), data)
    return str(root / 'bin' / 'ffmpeg.exe')


def build_threadsafe_dfttest_windows():
    if not shutil.which('git'):
        print('  skipped: needs git. RF Strong and the noise profile then use one DFTTest worker.')
        return
    step('Thread-safe DFTTest (built locally with llvm-mingw, about 190 MB download)')
    wheel = site_packages() / 'vapoursynth' / 'plugins' / 'dfttest'
    with tempfile.TemporaryDirectory(prefix='videoteka-dfttest-') as directory:
        build = Path(directory)
        source = build / 'source'
        subprocess.check_call(['git', 'clone', '--quiet', '--depth', '1', '--branch', DFTTEST_SOURCE[1],
                               DFTTEST_SOURCE[0], str(source)])
        commit = subprocess.check_output(['git', '-C', str(source), 'rev-parse', 'HEAD'], text=True).strip()
        if commit != DFTTEST_SOURCE[2]:
            raise RuntimeError(f'Unexpected DFTTest commit {commit}')
        subprocess.check_call(['git', '-C', str(source), 'apply', str(PROJECT / 'tools' / 'patches' / 'dfttest-threadsafe.patch')])
        write(build / 'include' / 'fftw3.h', fetch(*FFTW_HEADER))
        compiler_root = build / 'llvm-mingw'
        for name, data in archive_files(fetch(*LLVM_MINGW), LLVM_MINGW[0]).items():
            parts = Path(name).parts
            if len(parts) > 1:
                write(compiler_root / Path(*parts[1:]), data)
        bin_directory = compiler_root / 'bin'
        environment = dict(os.environ, PATH=str(bin_directory) + os.pathsep + os.environ.get('PATH', ''))
        run = lambda *command: subprocess.check_call([str(part) for part in command], cwd=build, env=environment)
        # Import libraries for the wheel's FFTW DLLs, which the plug-in loads beside itself.
        for dll in FFTW_DLLS:
            definition = build / dll.replace('.dll', '.def')
            definition.write_bytes(subprocess.check_output([bin_directory / 'gendef.exe', '-', wheel / dll], env=environment))
            run(bin_directory / 'llvm-dlltool.exe', '-m', 'i386:x86-64', '-d', definition, '-D', dll,
                '-l', build / dll.replace('.dll', '.a'))
        compiler = bin_directory / 'x86_64-w64-mingw32-clang++.exe'
        common = ['-std=c++17', '-O3', '-fvisibility=hidden', '-fno-math-errno', '-fno-trapping-math', '-DDFTTEST_X86',
                  '-mfpmath=sse', '-msse2', f'-I{site_packages() / "vapoursynth" / "include"}', f'-I{build / "include"}']
        units = {'DFTTest.cpp': [], 'DFTTest_SSE2.cpp': [], 'DFTTest_AVX2.cpp': ['-mavx2', '-mfma'],
                 'DFTTest_AVX512.cpp': ['-mavx512f', '-mavx512vl', '-mavx512bw', '-mavx512dq', '-mfma'],
                 'VCL2/instrset_detect.cpp': []}
        objects = []
        for unit, flags in units.items():
            objects.append(build / (Path(unit).stem + '.o'))
            run(compiler, *common, *flags, '-c', source / 'DFTTest' / unit, '-o', objects[-1])
        plugin = build / 'stax-dfttest-threadsafe.dll'
        # -static: libc++ and winpthreads inside the DLL, so it needs only FFTW and the Windows CRT.
        run(compiler, '-shared', '-static', '-o', plugin, *objects, *(build / dll.replace('.dll', '.a') for dll in FFTW_DLLS))
        target = PLUGINS / 'stax-dfttest'
        for dll in FFTW_DLLS:
            write(target / dll, (wheel / dll).read_bytes())
        write(target / plugin.name, plugin.read_bytes())
        write(TOOLS / 'licenses' / 'dfttest-threadsafe' / 'LICENSE', (source / 'LICENSE').read_bytes())
    print('  installed patched DFTTest (stax_dfttest namespace, GPL-3.0). RF Strong can now use multiple workers.')


def build_threadsafe_dfttest(portable=False):
    if WINDOWS:
        build_threadsafe_dfttest_windows()
        return
    if not shutil.which(os.environ.get('CXX', 'g++')) or subprocess.run(['pkg-config', '--exists', 'fftw3f']).returncode != 0:
        if portable:
            raise RuntimeError('--portable needs g++ and FFTW (fftw3f) for the thread-safe DFTTest.')
        print('  skipped: needs g++ and FFTW (fftw3f). RF Strong and the noise profile then use one DFTTest worker.')
        return
    step('Thread-safe DFTTest (built locally)')
    environment = dict(os.environ, VS_INCLUDE=str(site_packages() / 'vapoursynth' / 'include'))
    if portable:
        environment['BUNDLE_FFTW'] = '1'   # FFTW beside the plug-in: the other computer may not have it
    subprocess.check_call(['bash', str(PROJECT / 'tools' / 'install-dfttest-threadsafe.sh')], env=environment)


def verify(encoders, ffmpeg):
    step('Check')
    script = f'''
import sys, vapoursynth as vs
sys.path.insert(0, {str(SCRIPTS)!r})
core = vs.core
missing = [n for n in {NAMESPACES!r} if not hasattr(core, n)]
if missing:
    raise SystemExit("missing plug-ins: " + ", ".join(missing))
import havsfunc, mvsfunc, finesharp, numpy
clip = core.std.BlankClip(width=64, height=48, format=vs.YUV420P8, length=8)
clip = core.znedi3.nnedi3(clip, field=1)
print("VapourSynth", vs.__version__.release_major, "with", len(list(core.plugins())), "plug-ins: OK")
print("thread-safe DFTTest:", "OK" if hasattr(core, "stax_dfttest") else "not built (RF Strong uses one worker)")
'''
    environment = dict(os.environ, VAPOURSYNTH_EXTRA_PLUGIN_PATH=str(PLUGINS))
    subprocess.check_call([str(VENV_PYTHON), '-c', script], env=environment)
    # The real vspipe, as the app calls it (Scripts/vspipe.exe and bin/vspipe are pip launchers).
    vspipe = site_packages() / 'vapoursynth' / ('vspipe.exe' if WINDOWS else 'vspipe')
    subprocess.check_call([str(vspipe), '--version'], stdout=subprocess.DEVNULL)
    print('vspipe: OK')
    for encoder in encoders:
        result = subprocess.run([str(encoder), '--version'], capture_output=True, text=True)
        print(encoder.name + ':', ((result.stdout or result.stderr).splitlines() or [f'exit {result.returncode}'])[0])
    print('ffmpeg:', subprocess.run([ffmpeg, '-version'], capture_output=True, text=True).stdout.splitlines()[0])


def main():
    # Windows consoles and redirected output default to a code page without '→'.
    for stream in (sys.stdout, sys.stderr):
        stream.reconfigure(encoding='utf-8', errors='replace')
    os.environ.setdefault('PYTHONIOENCODING', 'utf-8')
    parser = argparse.ArgumentParser(description=__doc__.split('\n')[0])
    parser.add_argument('--gpu', choices=['auto', 'intel', 'nvidia', 'amd'], default='auto')
    parser.add_argument('--skip-uvr', action='store_true', help='leave out UVR Denoise-Debleed (about 1 GB)')
    parser.add_argument('--portable', action='store_true',
                        help='movable .tools for a release: standalone Python, all encoders, FFmpeg, no UVR')
    parser.add_argument('--tools-dir', type=Path, help='install into this folder instead of .tools')
    parser.add_argument('--add-encoder', choices=['intel', 'nvidia', 'amd'],
                        help='install only this GPU\'s encoder beside the others; choose it in Preferences')
    args = parser.parse_args()
    if args.tools_dir:
        global TOOLS, VENV, VENV_PYTHON, PLUGINS, SCRIPTS
        TOOLS = args.tools_dir.resolve()
        VENV = TOOLS / 'vs'
        VENV_PYTHON = VENV / ('Scripts/python.exe' if WINDOWS else 'bin/python')
        PLUGINS = TOOLS / 'vapoursynth' / 'plugins'
        SCRIPTS = TOOLS / 'python'
        os.environ['TOOLS_DIR'] = str(TOOLS)   # tools/install-dfttest-threadsafe.sh
    if args.add_encoder:
        TOOLS.mkdir(exist_ok=True)
        encoder = install_encoder(args.add_encoder)
        result = subprocess.run([str(encoder), '--version'], capture_output=True, text=True)
        print(encoder.name + ':', ((result.stdout or result.stderr).splitlines() or [f'exit {result.returncode}'])[0])
        print('Choose the GPU in Export › GPU.')
        return
    if platform.machine().lower() not in ('x86_64', 'amd64') or sys.version_info < (3, 12):
        raise SystemExit('Needs x86-64 and Python 3.12 or newer.')
    if args.portable:
        TOOLS.mkdir(exist_ok=True)
        install_venv(portable=True)
        install_native_plugins()
        install_scripts()
        install_qtgmc_gpu()
        encoders = [install_encoder(vendor) for vendor in ENCODERS]
        ffmpeg = install_ffmpeg(portable=True)
        build_threadsafe_dfttest(portable=True)
        verify(encoders, ffmpeg)
        print(f'\nDone: portable tools in {TOOLS}')
        return
    gpu = args.gpu
    if gpu == 'auto':
        gpu, found = detect_gpu()
        print('GPUs found:', ', '.join(found) or 'none', '→ using', gpu or 'none')
        if gpu is None:
            raise SystemExit('No Intel, NVIDIA or AMD GPU found; pass --gpu.')
    TOOLS.mkdir(exist_ok=True)
    install_venv()
    install_native_plugins()
    install_scripts()
    install_qtgmc_gpu()
    encoder = install_encoder(gpu)
    ffmpeg = install_ffmpeg()
    build_threadsafe_dfttest()
    if not args.skip_uvr:
        step('UVR Denoise-Debleed')
        subprocess.check_call([sys.executable, str(PROJECT / 'tools' / 'install-uvr-denoise.py'), '--gpu', gpu])
    verify([encoder], ffmpeg)
    print(f'\nDone: {gpu} setup in {TOOLS}')


if __name__ == '__main__':
    main()
