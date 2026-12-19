#!/usr/bin/env python3
"""Compare one/eight-worker DFTTest and RF Strong on 10-bit SD video.

DFTTest plans its FFTs with FFTW_PATIENT, which picks algorithms by timing them: even one worker
can then round a sample differently from run to run (also with the original plug-in). Parallel
output may therefore differ from one worker by at most 1 in a few samples; a worker-buffer race
corrupts whole blocks, which this check still rejects."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
import shutil
import sys
import time

import numpy

root = Path(__file__).resolve().parent.parent
windows = sys.platform == 'win32'
# tools/setup.py places the plug-in, vspipe and (on Windows) ffmpeg under .tools.
default_plugin = (root / '.tools/vapoursynth/plugins/stax-dfttest/stax-dfttest-threadsafe.dll' if windows
                  else root / '.tools/vapoursynth/plugins/stax-dfttest-threadsafe.so')
ffmpeg = str(root / '.tools/ffmpeg/bin/ffmpeg.exe') if windows else 'ffmpeg'
venv_vspipe = (root / '.tools/vs/Lib/site-packages/vapoursynth/vspipe.exe' if windows
               else root / '.tools/vs/bin/vspipe')
vspipe = str(venv_vspipe) if venv_vspipe.exists() else shutil.which('vspipe') or 'vspipe'
parser = argparse.ArgumentParser()
parser.add_argument('--plugin', default=str(default_plugin))
parser.add_argument('--source')
parser.add_argument('--single', action='store_true')
parser.add_argument('--dump', type=Path, help='Optional directory for single-worker raw frames')
parser.add_argument('--legacy', action='store_true', help='Single-worker original plugin baseline')
parser.add_argument('--frames', type=int, default=48)
args = parser.parse_args()
namespace = 'dfttest' if args.legacy else 'stax_dfttest'
env = os.environ.copy()
env['VAPOURSYNTH_EXTRA_PLUGIN_PATH'] = str(root / '.tools/vapoursynth/plugins')
env['PYTHONPATH'] = str(root / '.tools/python')
with tempfile.TemporaryDirectory(prefix='stax-rf-threading-') as folder:
    folder = Path(folder)
    source = Path(args.source).resolve() if args.source else folder / 'source.mkv'
    if not args.source:
        subprocess.run([ffmpeg, '-v', 'error', '-filter_threads', '1', '-f', 'lavfi', '-i',
            'testsrc2=size=720x576:rate=25,noise=alls=12:allf=t+u:all_seed=721,format=yuv422p10le,setfield=tff',
            '-frames:v', str(args.frames), '-c:v', 'ffv1', str(source)], check=True)
    results = []
    for mode in ['spectral', 'rf']:
        reference = None
        for workers in ([1] if args.legacy or args.single else [1, 8, 8, 8]):
            script = folder / 'test.vpy'
            script.write_text(f'''import vapoursynth as vs
import havsfunc
core = vs.core
if not hasattr(core, {namespace!r}):
    core.std.LoadPlugin({json.dumps(str(Path(args.plugin).resolve()))})
core.num_threads = {workers}
core.max_cache_size = 512
clip = core.bs.VideoSource(source={json.dumps(str(source))}, track=0, cachemode=0)
clip = core.std.Trim(clip, first=0, last={args.frames - 1})
clip = core.std.SetFieldBased(clip, 2)
'''+('''clip = havsfunc.SMDegrain(clip, tr=3, thSAD=650, thSADC=900, RefineMotion=True,
    contrasharp=False, interlaced=True, tff=True, prefilter=1, limit=32, limitc=48, thSCD1=400, thSCD2=130)
''' if mode == 'rf' else '')+f'''clip = core.std.SeparateFields(clip, tff=True)
clip = core.{namespace}.DFTTest(clip, sigma=8, tbsize=1, sbsize=16, sosize=12, planes=[0])
clip = core.{namespace}.DFTTest(clip, sigma=16, tbsize=1, sbsize=16, sosize=12, planes=[1, 2])
clip = havsfunc.Weave(clip, tff=True)
clip.set_output()
''')
            start = time.monotonic()
            digest = hashlib.sha256()
            size = 0
            frames = bytearray()
            dump = None
            if args.dump and workers == 1:
                args.dump.mkdir(parents=True, exist_ok=True)
                dump = (args.dump / f'{namespace}-{mode}.raw').open('wb')
            with (folder / 'stderr.txt').open('wb') as errors:
                process = subprocess.Popen([vspipe, '--requests', '16', str(script), '-'], env=env,
                    stdout=subprocess.PIPE, stderr=errors)
                while block := process.stdout.read(1048576):
                    if dump:
                        dump.write(block)
                    digest.update(block)
                    frames += block
                    size += len(block)
                code = process.wait()
            if dump:
                dump.close()
            if code:
                raise RuntimeError((folder / 'stderr.txt').read_text())
            elapsed = time.monotonic() - start
            samples = numpy.frombuffer(bytes(frames), dtype=numpy.uint16).astype(numpy.int32)
            if reference is None:
                reference = samples
            assert samples.size == reference.size, f'{mode}: output size differs from single-worker output'
            difference = numpy.abs(samples - reference)
            changed = int(numpy.count_nonzero(difference))
            assert int(difference.max(initial=0)) <= 1 and changed <= samples.size // 1000, \
                f'{mode}: {changed} samples differ, by up to {int(difference.max())}: worker buffers are not thread-safe'
            row = {'mode': mode, 'workers': workers, 'seconds': round(elapsed, 3), 'rounding_differences': changed,
                   'fps': round(args.frames / elapsed, 2), 'bytes': size, 'sha256': digest.hexdigest()}
            results.append(row)
            print(json.dumps(row), flush=True)
    print('PASS: single-worker baseline.' if args.legacy or args.single else 'PASS: repeated parallel spectral/full RF runs match one worker (FFTW rounding at most 1).', flush=True)
