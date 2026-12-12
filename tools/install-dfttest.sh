#!/usr/bin/env bash
set -euo pipefail
project_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
download_dir="$(mktemp -d)"
trap 'rm -rf -- "$download_dir"' EXIT
curl -fL --retry 2 'https://github.com/RyougiKukoc/VapourSynth-DFTTest-api4/releases/download/v1.1/dfttest-linux-x86_64.zip' -o "$download_dir/dfttest.zip"
printf '%s  %s\n' '4e74e00e4ce8c87aee2c0859e907b4a79ed41e2804bcb2b28ff35139cdd26d07' "$download_dir/dfttest.zip" | sha256sum -c -
python3 - "$download_dir/dfttest.zip" "$project_dir" <<'PY'
import pathlib, sys, zipfile
root = pathlib.Path(sys.argv[2]) / '.tools'
with zipfile.ZipFile(sys.argv[1]) as archive:
    for source, target in [
        ('dfttest/dfttest.so', root / 'vapoursynth/plugins/dfttest.so'),
        ('dfttest/LICENSE', root / 'licenses/dfttest/LICENSE')
    ]:
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(archive.read(source))
print('Installed DFTTest v1.1 (GPL-3.0) into project-local .tools. Requires VapourSynth R79+ on Linux x86_64.')
PY
