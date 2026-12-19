#!/usr/bin/env bash
set -euo pipefail
project_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
tools_dir="${TOOLS_DIR:-$project_dir/.tools}"
build_dir="$(mktemp -d)"
trap 'rm -rf -- "$build_dir"' EXIT
# Keep the original plugin alongside this patched, separately named namespace.
git clone --quiet --depth 1 --branch v1.1 https://github.com/RyougiKukoc/VapourSynth-DFTTest-api4.git "$build_dir/source"
test "$(git -C "$build_dir/source" rev-parse HEAD)" = e11c7ea2564843b531f0ec366a6219b293ae7948
git -C "$build_dir/source" apply "$project_dir/tools/patches/dfttest-threadsafe.patch"
# VS_INCLUDE: VapourSynth headers of the project venv (tools/setup.py); otherwise the system's.
if [[ -n "${VS_INCLUDE:-}" ]]; then
  read -r -a dependency_flags <<< "-I$VS_INCLUDE $(pkg-config --cflags fftw3f)"
else
  read -r -a dependency_flags <<< "$(pkg-config --cflags vapoursynth fftw3f)"
fi
common=(-std=c++17 -O3 -fPIC -fvisibility=hidden -fno-math-errno -fno-trapping-math -DDFTTEST_X86 -mfpmath=sse -msse2 "${dependency_flags[@]}")
compiler="${CXX:-g++}"
"$compiler" "${common[@]}" -c "$build_dir/source/DFTTest/DFTTest.cpp" -o "$build_dir/main.o"
"$compiler" "${common[@]}" -c "$build_dir/source/DFTTest/DFTTest_SSE2.cpp" -o "$build_dir/sse2.o"
"$compiler" "${common[@]}" -mavx2 -mfma -c "$build_dir/source/DFTTest/DFTTest_AVX2.cpp" -o "$build_dir/avx2.o"
"$compiler" "${common[@]}" -mavx512f -mavx512vl -mavx512bw -mavx512dq -mfma -c "$build_dir/source/DFTTest/DFTTest_AVX512.cpp" -o "$build_dir/avx512.o"
"$compiler" "${common[@]}" -c "$build_dir/source/DFTTest/VCL2/instrset_detect.cpp" -o "$build_dir/instrset.o"
# BUNDLE_FFTW (tools/setup.py --portable): FFTW goes beside the plug-in, found through $ORIGIN.
link_flags=()
plugin_dir="$tools_dir/vapoursynth/plugins"
if [[ -n "${BUNDLE_FFTW:-}" ]]; then
  link_flags=(-Wl,-rpath,'$ORIGIN')
  plugin_dir="$plugin_dir/stax-dfttest"
fi
"$compiler" -shared -pthread "$build_dir/"*.o "${link_flags[@]}" -lfftw3f -lfftw3f_threads -o "$build_dir/stax-dfttest-threadsafe.so"
mkdir -p "$plugin_dir" "$tools_dir/licenses/dfttest-threadsafe"
cp "$build_dir/source/LICENSE" "$tools_dir/licenses/dfttest-threadsafe/LICENSE"
if [[ -n "${BUNDLE_FFTW:-}" ]]; then
  fftw_libdir="$(pkg-config --variable=libdir fftw3f)"
  cp -L "$fftw_libdir/libfftw3f.so.3" "$fftw_libdir/libfftw3f_threads.so.3" "$plugin_dir/"
fi
# Atomic replacement leaves any currently running renderer's loaded module intact.
cp "$build_dir/stax-dfttest-threadsafe.so" "$plugin_dir/stax-dfttest-threadsafe.so.new"
mv "$plugin_dir/stax-dfttest-threadsafe.so.new" "$plugin_dir/stax-dfttest-threadsafe.so"
printf '%s\n' 'Installed patched DFTTest (stax_dfttest namespace, GPL-3.0). RF Strong can now use multiple workers.'
