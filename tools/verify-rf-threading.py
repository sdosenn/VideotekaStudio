#!/usr/bin/env python3
"""Compare deterministic one/eight-worker DFTTest and RF Strong on 10-bit SD video."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
import time

root = Path(__file__).resolve().parent.parent
parser = argparse.ArgumentParser()
parser.add_argument('--plugin', default=str(root / '.tools/vapoursynth/plugins/stax-dfttest-threadsafe.so'))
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
        subprocess.run(['ffmpeg', '-v', 'error', '-filter_threads', '1', '-f', 'lavfi', '-i',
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
            dump = None
            if args.dump and workers == 1:
                args.dump.mkdir(parents=True, exist_ok=True)
                dump = (args.dump / f'{namespace}-{mode}.raw').open('wb')
            with (folder / 'stderr.txt').open('wb') as errors:
                process = subprocess.Popen(['vspipe', '--requests', '16', str(script), '-'], env=env,
                    stdout=subprocess.PIPE, stderr=errors)
                while block := process.stdout.read(1048576):
                    if dump:
                        dump.write(block)
                    digest.update(block)
                    size += len(block)
                code = process.wait()
            if dump:
                dump.close()
            if code:
                raise RuntimeError((folder / 'stderr.txt').read_text())
            elapsed = time.monotonic() - start
            identity = (size, digest.hexdigest())
            if reference is None:
                reference = identity
            assert identity == reference, f'{mode}: multithreaded pixels differ from single-worker output'
            row = {'mode': mode, 'workers': workers, 'seconds': round(elapsed, 3),
                   'fps': round(args.frames / elapsed, 2), 'bytes': size, 'sha256': digest.hexdigest()}
            results.append(row)
            print(json.dumps(row), flush=True)
    print('PASS: single-worker baseline.' if args.legacy or args.single else 'PASS: repeated parallel spectral/full RF runs are byte-identical to one worker.', flush=True)
