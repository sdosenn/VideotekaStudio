# AI upscale dependencies

AI upscale is optional and defaults to Off. `tools/install-ai-upscale.py` installs
pinned binaries/model files under `.tools/ai-upscale`, without modifying system
packages. The full installer includes Intel OpenVINO and Vulkan compatibility
runtimes (Linux x86-64, glibc 2.35+). `--vulkan-only` skips OpenVINO. To add just
the Intel runtime to an existing installation use `tools/install-ai-openvino.py`.
Auto selects OpenVINO when Linux DRM reports an Intel GPU; other GPUs use Vulkan.
Both backends can also be chosen explicitly, and device indices belong to the
selected backend. An OpenVINO selection always requests `GPU.<index>`: CPU and
silent NCNN fallback are not enabled.

- Intel runtime: vs-mlrt OpenVINO plugin, package `vapoursynth-mlrt-ov==17.0` from
  the same vs-wheels distribution/source repositories below. The wheel includes
  the OpenVINO runtime, GPU plugin and private oneTBB library; relative library
  paths are preserved. GPL-3.0-or-later wrapper license and Apache-2.0 OpenVINO /
  oneTBB licenses are included here and retained in the installed runtime.
- Vulkan runtime: vs-mlrt NCNN Vulkan plugin, package `vapoursynth-mlrt-ncnn==17.0` from
  Jaded Encoding Thaumaturgy's vs-wheels distribution. Package metadata identifies
  https://github.com/Ichunjo/vs-mlrt as source and
  https://github.com/Jaded-Encoding-Thaumaturgy/vs-wheels as the wheel build source.
  Original project: https://github.com/AmusementClub/vs-mlrt . GPL-3.0; license
  included here and the package metadata/licenses are retained under `.tools/licenses/vsncnn`.
  The wheel also supplies its private OpenMP runtime; its original relative
  directory structure is preserved so its RPATH works.
- Model: `realesr-general-x4v3.onnx`, converted model distributed at
  https://huggingface.co/Heliosoph/realesrgan-onnx . Original Real-ESRGAN project:
  https://github.com/xinntao/Real-ESRGAN . BSD-3-Clause license is included here.
  Wheel and ONNX downloads are verified against SHA-256 hashes in the installer.

The General model is compact, works per frame and internally produces 4x output;
the renderer resizes it to the selected output dimensions. OpenVINO uses its
internal GPU FP16 inference with float32 input/output, processes whole SD frames,
and caches compiled models in `.tools/cache/ai-openvino`. Inputs larger than
768px on either axis use bounded tiles. One stream is retained: testing two
showed no material gain. The Vulkan compatibility backend stays FP32 because
NCNN FP16 produced stripes on the tested Arc/Mesa driver. This does not apply to
OpenVINO FP16, which was checked against the NCNN FP32 reference. It runs on progressive
frames after optional QTGMC, framing and crop, then blends with the standard
Spline36 resize in the source color format after converting the model's RGB
output back to that format. No extra denoise is silently enabled. FineSharp/color
controls run before AI upscale, and watermark composition remains last. The per-frame
model can change fine text or cause temporal flicker; the 10-second test export
is intended for judging actual moving footage. This is an open-source AI
upscaler, not Topaz Starlight or a diffusion model.

Strength 0 bypasses GPU/model loading. Other settings apply equally to full
exports, bounded test exports, processed screenshots and thumbnail PNGs.
Timeline playback keeps its existing fast preview. Project version 19 stores
backend/model/strength/GPU and undo/redo/defaults retain these settings. Existing
AI projects without a backend field default to Auto, so Intel users adopt
OpenVINO without changing the model or strength. Processed-still cache v2 avoids
reusing previously generated frames after this backend change.

GPU integration checks:
`dotnet run --project StaxRipOff.Tests -- --ai-upscale-integration`
They perform real inference, verify zero/full/half-strength pixels, QTGMC and
output dimensions, and export a cropped timeline range including independent
A1 audio. Running outside a restrictive device sandbox may be necessary.


Performance validation: `test-results/ai-performance` records isolated old/new
backend timings and a full 10-second psiho export (RF Strong, QTGMC Slow,
SourceMatch 2, GPU interpolation, watermark, audio, actual QSV AV1). Full export
was 45.84s for 500 frames; AI + render was 15.51fps. Isolated OpenVINO AI was
27.45fps vs 0.062fps for the previous NCNN FP32 path. The model/resolutions were
unchanged. A full-strength real-frame comparison had RGB mean error 0.143/255
and 99th percentile 1/255. Results depend on scene/filter/resolution choices.
Reproduce with `dotnet run --project StaxRipOff.Tests -- --ai-performance-integration /path/to/project.srop`.
