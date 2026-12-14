# NNEDI3 Vulkan for QTGMC

Optional GPU interpolation uses HolyWu's `vapoursynth-nnedi3vk` 1.0:
https://github.com/HolyWu/VapourSynth-nnedi3vk

`tools/setup.py` installs the PyPI wheel (`vapoursynth-nnedi3vk==1.0`, Linux or Windows) into the
VapourSynth venv and copies its plug-in folder to `.tools/qtgmc-gpu`. The wheel's plugin/weights layout and GPL
license are retained; this directory includes the GPL-3.0-or-later license too.
No system libraries or drivers are replaced. The plugin requires Vulkan 1.4.

`QtgmcGpuService` replaces havsfunc's NNEDI3 interpolation helper only, including
the NNEDI3 calls in SourceMatch. Other QTGMC filters retain the original CPU
algorithm. Non-NNEDI3 interpolation modes use the original helper. Vulkan runs
FP32 (`coopvec=False`); NVIDIA-only FP16 cooperative vectors are not enabled.
GPU index is explicit. Missing plugin/unsupported GPU errors are reported, not
silently substituted. CPU remains the default for compatibility.

Real AV1 exports with QTGMC Slow/SourceMatch 2 were checked on Intel Arc A750.
The performance comparison is in `test-results/export-performance`: GPU NNEDI3
alone did not materially speed up the combined RF Strong + QTGMC pipeline.
Moving FineSharp to source resolution is a separate option and changes the
scale of sharpening, so it is not silently enabled for existing projects.
