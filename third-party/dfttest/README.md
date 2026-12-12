DFTTest worker-buffer synchronization
===================================

Upstream: https://github.com/RyougiKukoc/VapourSynth-DFTTest-api4
Pinned source: e11c7ea2564843b531f0ec366a6219b293ae7948 (v1.1)
License: GPL-3.0 (LICENSE in this directory).

`tools/patches/dfttest-threadsafe.patch` is our change to the upstream source.
It protects concurrent lookup/insertion in all four per-thread buffer maps with
std::shared_mutex. Allocation takes an exclusive lock; scalar/SSE2/AVX2/AVX512
processing holds a shared lock so existing workers execute concurrently without
racing a map rehash. Denoising parameters and pixel kernels are unchanged.

The patched binary registers a distinct `stax_dfttest` namespace, leaving the
original `dfttest` plugin available. RF Strong selects multiple VS workers only
when this namespace is available; older/custom tool installations fall back to
one worker. Build with `bash tools/install-dfttest-threadsafe.sh` (Linux x86-64,
g++, git, VapourSynth development headers, pkg-config and FFTW float libraries).
The installer fetches and verifies the exact upstream revision, applies the
included patch and builds a project-local .so. No system library is replaced.

Validation on 720×576 10-bit 4:2:2 synthetic moving/noisy material: repeated
eight-worker RF output was byte-identical to this build with one worker. The
rebuild differs from the upstream release binary by at most one 10-bit code
value on about 0.002% of samples (consistent with numerical rounding in the different build); filter parameters and kernels are unchanged. Example timings and
comparison statistics are in test-results/rf-threading*.json.
