#!/usr/bin/env python3
"""Install everything Videoteka Studio needs into .tools (Linux or Windows, x86-64).

    python3 tools/setup.py [--gpu auto|intel|nvidia|amd] [--skip-uvr]

Steps, all pinned by version and, for direct downloads, SHA-256:
  1. .tools/vs        Python venv with VapourSynth R82 and the plug-ins published as wheels
  2. .tools/vapoursynth/plugins   fmtconv, RemoveGrain, EEDI3m (+ thread-safe DFTTest built on Linux)
  3. .tools/python    mvsfunc and FineSharp scripts
  4. .tools/qtgmc-gpu NNEDI3 Vulkan for GPU QTGMC (any Vulkan GPU)
  5. encoder for the GPU: QSVEncC (Intel), NVEncC (NVIDIA) or VCEEncC (AMD)
  6. FFmpeg on Windows (Linux uses the system ffmpeg)
  7. UVR Denoise-Debleed (tools/install-uvr-denoise.py), engine chosen for the GPU
  8. a check that every component loads
Re-running replaces the components; caches and UVR's converted model are kept.
No system packages are changed. Needs Python 3.12+; Linux also needs ffmpeg and ffprobe.
"""
import argparse
import hashlib
import io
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
FFMPEG_WINDOWS = ('https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip',
                  'b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd')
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
        import py7zr
        with tempfile.TemporaryDirectory() as directory, py7zr.SevenZipFile(io.BytesIO(data)) as archive:
            archive.extractall(directory)
            return {safe(str(path.relative_to(directory)).replace('\\', '/')): path.read_bytes()
                    for path in Path(directory).rglob('*') if path.is_file()}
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


def install_venv():
    step('VapourSynth R82 and wheel plug-ins → .tools/vs')
    if VENV.exists():
        shutil.rmtree(VENV)
    subprocess.check_call([sys.executable, '-m', 'venv', str(VENV)])
    pip = [str(VENV_PYTHON), '-m', 'pip', 'install', '--disable-pip-version-check', '--quiet']
    subprocess.check_call(pip + ['--upgrade', 'pip'])
    subprocess.check_call(pip + WHEELS)
    url, sha256 = DFTTEST[TARGET]
    with tempfile.TemporaryDirectory() as directory:
        wheel = Path(directory) / url.rsplit('/', 1)[1]
        wheel.write_bytes(fetch(url, sha256))
        subprocess.check_call(pip + [str(wheel)])
    # Registers this venv's Python for vspipe (an entry in the user's vapoursynth.toml).
    subprocess.check_call([str(VENV_PYTHON), '-m', 'vapoursynth', 'config'])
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


def install_ffmpeg():
    if not WINDOWS:
        for tool in ('ffmpeg', 'ffprobe'):
            if not shutil.which(tool):
                raise RuntimeError(f'{tool} not found: install FFmpeg with your package manager.')
        return 'ffmpeg'
    step('FFmpeg 9.1 → .tools/ffmpeg')
    url, sha256 = FFMPEG_WINDOWS
    contents = archive_files(fetch(url, sha256), url)
    root = TOOLS / 'ffmpeg'
    if root.exists():
        shutil.rmtree(root)
    for name, data in contents.items():
        parts = Path(name).parts
        if len(parts) >= 2 and (parts[1] == 'bin' or parts[-1] == 'LICENSE'):
            write(root / Path(*parts[1:]), data)
    return str(root / 'bin' / 'ffmpeg.exe')


def build_threadsafe_dfttest():
    if WINDOWS:
        return
    if not shutil.which(os.environ.get('CXX', 'g++')) or subprocess.run(['pkg-config', '--exists', 'fftw3f']).returncode != 0:
        print('  skipped: needs g++ and FFTW (fftw3f). RF Strong and the noise profile then use one DFTTest worker.')
        return
    step('Thread-safe DFTTest (built locally)')
    environment = dict(os.environ, VS_INCLUDE=str(site_packages() / 'vapoursynth' / 'include'))
    subprocess.check_call(['bash', str(PROJECT / 'tools' / 'install-dfttest-threadsafe.sh')], env=environment)


def verify(encoder, ffmpeg):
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
'''
    environment = dict(os.environ, VAPOURSYNTH_EXTRA_PLUGIN_PATH=str(PLUGINS))
    subprocess.check_call([str(VENV_PYTHON), '-c', script], env=environment)
    vspipe = VENV / ('Scripts/vspipe.exe' if WINDOWS else 'bin/vspipe')
    subprocess.check_call([str(vspipe), '--version'], stdout=subprocess.DEVNULL)
    print('vspipe: OK')
    result = subprocess.run([str(encoder), '--version'], capture_output=True, text=True)
    print(encoder.name + ':', (result.stdout or result.stderr).splitlines()[0] if (result.stdout or result.stderr) else f'exit {result.returncode}')
    print('ffmpeg:', subprocess.run([ffmpeg, '-version'], capture_output=True, text=True).stdout.splitlines()[0])


def main():
    parser = argparse.ArgumentParser(description=__doc__.split('\n')[0])
    parser.add_argument('--gpu', choices=['auto', 'intel', 'nvidia', 'amd'], default='auto')
    parser.add_argument('--skip-uvr', action='store_true', help='leave out UVR Denoise-Debleed (about 1 GB)')
    args = parser.parse_args()
    if platform.machine().lower() not in ('x86_64', 'amd64') or sys.version_info < (3, 12):
        raise SystemExit('Needs x86-64 and Python 3.12 or newer.')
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
    verify(encoder, ffmpeg)
    print(f'\nDone: {gpu} setup in {TOOLS}')


if __name__ == '__main__':
    main()
