# Videoteka Studio

An Avalonia/.NET 10 prototype for cutting and exporting interlaced video. Source media remains untouched while editing: preview and trimming use the original video, while QTGMC, upscaling, FineSharp, and Intel QSV HEVC are applied only during export.

## Current features

- Resolve-style startup Project Manager with New Project and Open Project actions
- File → Recent Projects and startup cards for the twelve most recently opened/saved projects, with the first saved screenshot above the project name; previews and history persist across app restarts
- Save and reopen `.vtsp` project files (older `.srop` projects still open) with `Save`, `Save As`, `Ctrl+S`, and `Ctrl+Shift+S`
- Preserve Media Pool references, timeline layout, trims, audio settings, framing, playhead, timeline zoom, and export settings
- Switch between the Select tool (`A`) and Blade tool (`B`) to move, trim, or split timeline clips
- Reorder clips by dragging: a clip can jump over its neighbours into any free gap it fits (on V1 and A1 for linked clips), landing in the gap nearest the pointer
- Edit-menu Undo (`Ctrl+Z`) and Redo (`Ctrl+Shift+Z` or `Ctrl+Y`), with one undo step per drag and history reset for each project
- Scroll the timeline with the bottom scrollbar or mouse wheel, including empty space after the last clip; resizing clips preserves the visible time range
- Delete the selected timeline segment with `Delete` without moving any other clips
- Preserve empty timeline gaps during export as black video with silence, encoded through Intel QSV
- Add a project-wide W1 watermark image, position and resize it in the viewer, and enter an exact rotation angle
- Clip watermark pixels outside the green output frame and composite the prepared overlay with Intel QSVEncC during export
- Preview watermark transforms in final-output coordinates so position, proportional size, rotation, and clipping match the rendered file
- Capture up to three full-quality stills at the playhead, reorder them in the thumbnail composer, position and zoom each image, stretch an optional divider image proportionally along each angled split, and export a 1920×1080 YouTube thumbnail
- Remember the latest watermark image, position, size, rotation, thumbnail watermark crop/height/position, and divider image/length across projects and app restarts; screenshots stay project-specific
- Import MOV, MKV, MP4, MXF, AVI, MTS, and M2TS files
- Capture live V4L2 video with a selectable PipeWire/PulseAudio input, optional audio monitoring, and a live preview
- Live capture input gain from −36 to +20 dB with a stereo input VU meter (peaks after gain, amber at −6 dBFS, red and a CLIPPING warning at 0 dBFS). The meter keeps running while recording; gain is fixed once recording starts
- Detect analog capture cards that enumerate only a pixel format by reading their active resolution and FPS, with PAL/NTSC TV-standard fallback
- Record compressed camera streams without video re-encoding, or use Intel VAAPI H.264 for raw V4L2 inputs; save the temporary MKV and append it to the timeline
- Original-source preview with per-clip brightness/contrast, audio, playback, and scrubbing
- Space plays/pauses even when buttons or lists have focus, while text and numeric inputs retain native keyboard behavior; Stop rewinds to timeline time zero and scrolls back to the start
- Toggle fullscreen preview with the viewer button, View menu, `P`, `Ctrl+F`, or `F11`; `Esc` exits and Space still controls playback without interrupting playback when switching views
- Continuous playhead scrubbing uses a smaller preview while dragging, skips obsolete pending seeks, and restores full preview quality on release
- Optional per-clip FFmpeg HQDN3D denoising (Off / Light / Medium / Strong), applied before preview scaling and before QTGMC/upscale during export; interlaced field parities have independent filter histories, and export uses a temporary lossless FFV1 intermediate
- Per-clip SMDegrain Light / Medium / Strong motion-compensated denoising, and RF Strong (SMDegrain + DFTTest spatial filtering). Full-quality paused preview and export preserve 10-bit 4:2:2 and field order; playback/scrubbing explicitly uses an HQDN3D proxy. Settings are saved with the clip and included in undo/redo. Start with Medium; inspect moving faces and fine text before using RF Strong.
- Per-clip noise profile denoise, built in: **Measure noise here** samples the tape noise on the flattest areas around the playhead, and the filter removes noise per frequency range and channel by that measurement.
- Per-video-clip Brightness (−100–100%) and Contrast (0–200%) controls with a reset button; changes instantly repaint the paused/live preview and persist through save/load, splits, Undo/Redo, and export
- Per-video-clip intro presets under **Clip · Intro**: *Fade in from black* or *CRT TV turn-on* (a dark tube, then the picture opens from the center of the output frame: it snaps to full height within the first 30% of the duration, then widens slowly), with a 0.2–5 s duration. The intro plays at the start of the clip in preview and export, persists in version 20 projects and Undo/Redo, and is not repeated on the right half after a split. Full export check: `dotnet run --project VideotekaStudio.Tests -- --intro-integration`
- Long exports are safe to interrupt: clips with denoise render in 10-minute chunks so the lossless pre-QTGMC copy stays around 10 GB, finished parts stay in a hidden `.videoteka-resume-…` folder next to the output, and exporting the same timeline to the same file again continues where it stopped (parts whose source or settings changed are rendered again; unused resume folders are removed after 14 days). Before starting, export checks the output drive for enough free space.
- Censor boxes under **Clip · Censor**: *Add box* starts a box at the playhead for 5 s; with it selected, drag on the preview to draw it, drag inside to move and drag edges or corners to resize. Each box has its own from/to time (seconds from the clip start, or *Playhead*) and style: *Pixelate*, *Blur* or *Black box*, with a big white *CENSORED* across the middle (the *CENSORED text* checkbox turns it off). Boxes are timed in source seconds, so trimming and splitting keep them on the same frames; they show in the preview and apply to export and processed screenshots, and persist in version 25 projects and Undo/Redo.
- Clip selection stays in the inspector while scrubbing or playing, so A1 volume and sync controls remain available beneath another video
- Separate V1 and A1 tracks with generated audio waveforms; audio-only clips can overlap video-only clips from another source, with independent trimming and correctly composed playback/export
- Second audio track A2 for music or narration under the tape audio. A1 and A2 are mixed at unity gain in preview and export (no automatic ducking); audio-only clips can be dragged between A1 and A2 where the other lane is free. Each audio track has an **M** mute button in its header; muted tracks are dimmed, skipped in preview and left out of the export, and the mute state is saved with the project (version 21)
- Import audio files (MP3, WAV, FLAC, M4A, AAC, OGG, Opus, WMA, AIFF, MKA) through Open or drag-and-drop. They join the Media Pool as audio-only media (cover art is ignored) and land on A2 by default, at the playhead or at the drop point on A1/A2, falling back to the other track if it is occupied
- Multiple imports populate the Media Pool while the timeline remains empty until clips are added
- Media Pool items display a thumbnail generated from the middle frame of each source file
- Drag external video files into the Media Pool or directly onto the timeline
- Drag Media Pool clips to a chosen timeline position, or double-click to append them
- Right-click a Media Pool clip to append video and audio or video only (V1), or insert audio only (A1 or A2) at the playhead without moving V1. Occupied audio ranges are reported instead of silently appending elsewhere. Stream selection persists through save/load, splitting, Undo/Redo, preview, and export
- Select a clip to edit its audio sync, gain, VU meter, and link settings
- Show audio shift directly by moving the waveform within its A1 segment
- Use the thicker green framing overlay to reposition, crop, and zoom the image. Large corner targets resize both axes; each edge independently resizes its axis with a directional cursor. Double-click to reset the full frame
- Keep the green output/crop frame as a single project-wide setting shared by every clip
- Link or unlink video and audio, with independent A1 In/Out trimming when unlinked
- Hold `Alt` and use the mouse wheel to zoom around the pointer; use the wheel alone to scroll a zoomed timeline
- Adjust audio sync from −5000 to +5000 ms, where positive values delay audio
- Adjust audio gain from −24 to +24 dB with stereo L/R preview meters
- Trim clips with timeline edge handles without changing the timeline scale
- Display source file names on V1 clips and drag clip bodies to reposition them on the timeline
- Move the playhead only from the ruler above the tracks
- The timeline ruler shows absolute time with zoom-dependent divisions, including milliseconds at high zoom; click or drag anywhere on the ruler to seek, even beyond the final clip
- Magnet (`N`) is enabled by default and snaps trimmed edges or either end of a moving clip to the stationary playhead within eight screen pixels; clip edits preserve the playhead position
- Use `I`, `O`, `Space`, `Left`, and `Right` keyboard shortcuts
- Configure QTGMC preset, SourceMatch, and sharpness
- Configure output resolution
- Configure FineSharp strength and equalization
- Encode HEVC Main or AV1 with Intel QSVEncC in 8-bit YUV 4:2:0 with one configurable CQP value
- Trim and remux AAC audio precisely
- Monitor and cancel exports; failures show scrollable, selectable error details without source-index progress spam and save complete diagnostics in `VideotekaStudio/ExportLogs` under the application configuration folder
- Export a multi-clip timeline by QSV-encoding its segments and concatenating them without another encode pass

## Running the application

```bash
cd /home/sinisa/Documents/ChatGPT/VideotekaStudio
./run.sh
```

Build without launching:

```bash
dotnet build /home/sinisa/Documents/ChatGPT/VideotekaStudio/VideotekaStudio.slnx
```

Run the timeline navigation and edit-history regression checks:

```bash
dotnet run --project /home/sinisa/Documents/ChatGPT/VideotekaStudio/VideotekaStudio.Tests/VideotekaStudio.Tests.csproj
```

Run the complete software line TBC recording check with a synthetic jittered interlaced video and test audio:

```bash
dotnet run --project /home/sinisa/Documents/ChatGPT/VideotekaStudio/VideotekaStudio.Tests/VideotekaStudio.Tests.csproj -- --line-tbc-integration
```

Software line TBC implementation and synthetic integration checks remain in the source for future use. Live Capture does not expose its controls or apply correction to preview/recording, including when older saved preferences enabled it.

The Export inspector contains paths for `vspipe`, `QSVEncC`, and the VapourSynth plugin directory. This checkout uses the system `/usr/bin/vspipe` and prebuilt tools in `.tools/` at the project root. The `.tools/` directory is local and ignored by Git; keep it alongside the project to preserve export. Older project files pointing to missing `/tmp` tools automatically fall back to these paths. The required Python filter modules are loaded from `.tools/python` during export. No export component was compiled locally.

Motion denoising uses the existing havsfunc/SMDegrain, MVTools and RemoveGrain dependencies. RF Strong additionally needs [DFTTest API4 v1.1](https://github.com/RyougiKukoc/VapourSynth-DFTTest-api4/releases/tag/v1.1), a GPL-3.0 frequency-domain Wiener filter. It is installed in this checkout; on another Linux x86_64 checkout with VapourSynth R79+, run `bash tools/install-dfttest.sh`. The installer verifies the pinned archive SHA-256 and preserves its license in `.tools/licenses/dfttest/LICENSE`.

RF Strong now uses up to eight VapourSynth workers when the synchronized `stax_dfttest` plugin is installed. The patch protects DFTTest's per-thread buffer maps while allowing concurrent pixel processing; filtering parameters remain unchanged. Build/install it with `bash tools/install-dfttest-threadsafe.sh`; source revision, patch and license are documented in `third-party/dfttest/README.md`. Custom tool installations without this plugin retain the safe one-worker fallback. `python3 tools/verify-rf-threading.py` compares repeated one/eight-worker runs byte for byte; `--legacy` provides an original-plugin baseline. SMDegrain-only modes also use up to eight workers.

The motion filter retains three source frames before and after the requested range and trims after filtering. Export prepares temporary FFV1 source and filtered files in a hidden directory beside the output, then cleans them up; this avoids filling a RAM-backed `/tmp`. Long archival clips need substantial free space on the output volume. Paused full-quality preview processes a short range and can take a moment. Extra sharpening can amplify remaining grain; reduce FineSharp when evaluating denoising.

Run `dotnet run --project VideotekaStudio.Tests -- --motion-denoise-integration` to validate real VapourSynth filtering against a clean moving reference with noise, a scene cut and independent interlaced fields, plus full QTGMC/audio composition through a CPU encoding adapter. The normal test run also covers saved settings and playback proxy selection.

Export reports live source decoding, source indexing, denoising, audio preparation, QTGMC/rendering and timeline joining. Each measurable stage shows its own percent, processed frames (or media seconds), observed throughput and approximate remaining time. ETA starts after enough progress samples arrive and refers to the current named stage; later stages have not yet been timed. The overall progress bar advances across stages/segments, while a separate elapsed clock keeps running during filter initialization and final container writing. These changes apply to exports started with the updated application.

Audio noise reduction is available per A1 clip. Choose 0.25–10 seconds of noise without speech/music using source seconds (or set its start from the playhead), then **Learn noise profile**. It enables the filter with 12dB reduction, sensitivity 6 and three smoothing bins. Start with 6–12dB reduction; stronger filtering or a contaminated profile can damage speech/music. Toggle the enable checkbox for A/B listening. Profiles and settings are embedded in project version 11, survive splits and undo/redo, and default to Off for older projects.

The DSP adapts [Audacity's noise reduction](third-party/audacity/README.md) under GPL-2.0-or-later. Preview streams decoded audio through the denoiser directly into playback; it no longer waits for a full-source cache. Export caches only the used source range plus 250 ms context on either side, keyed by source metadata, profile, settings, range and DSP version. Gain, shift and trims remain after denoising. Frequency smoothing now preserves bins identified as wanted signal instead of reducing their gain again. FFT twiddles/bit reversal are precomputed and the CPU kernels are optimized independently of Debug UI builds. Old denoise caches are ignored by the new DSP version. Source files are untouched; waveforms/VU still show source audio plus clip gain.

AI audio denoise: set **Method** to “AI · UVR Denoise-Debleed” in the audio noise reduction panel and enable it. This is Gabox's Mel-Band RoFormer `denoisedebleed.ckpt` from Ultimate Vocal Remover, run with ZFTurbo's model code. Nothing runs when the method is chosen: export cleans each source file once, whole, into `.tools/cache/audio-denoise/uvr` (44.1 kHz model, resampled back to 48 kHz). Preview plays the original audio until a cleaned file exists and uses it after that. Apply to all clips copies the method. Install with `python3 tools/install-uvr-denoise.py`: it converts the checkpoint to ONNX once (in a temporary CPU PyTorch environment that is deleted afterwards, together with the checkpoint unless `--keep-checkpoint`) and runs the model with OpenVINO, about 0.3 GB plus the 0.9 GB model. The network runs from `uvr.onnx`; STFT/iSTFT run in NumPy with the same maths as PyTorch, so the output matches the original PyTorch model within −86 dBFS on the GPU (FP16) and −131 dBFS on the CPU. The worker picks the fastest engine installed: OpenVINO on an Intel GPU, an ONNX Runtime GPU provider (CUDA, TensorRT, MIGraphX, DirectML, Core ML) when `onnxruntime` is installed in the venv, else the CPU. On an Arc A750 five minutes of tape take about 30 s (10x real time), so an hour takes about 6 minutes; the first run compiles the model into `.tools/uvr-denoise/ov-cache`. Check with `dotnet run --project VideotekaStudio.Tests -- --uvr-denoise-integration`. Sources and licenses: `third-party/uvr-denoise`.

Noise profile denoise: choose **Noise profile (measured, built-in)** under Video denoise, put the playhead on a frame with plain surfaces (walls, sky, studio background) and click **Measure noise here**. `noise_profile.py` (embedded in the app, written to `.tools/cache/noise-profile`) separates the fields, takes the 32 flattest blocks of each plane at full, half and quarter size, and stores them as the profile (content hash, saved with the project). Filtering, per field parity: DFTTest computes each plane's noise spectrum from those samples (`nlocation`) and filters full-size detail and, on downscaled copies, the low-frequency blotches typical of VHS chroma; MVTools Degrain averages three fields on each side along motion vectors searched on that prefiltered picture, with the threshold calculated from the measured noise level; a final, gentler spectral pass follows and 20 % of the original luma grain is kept so the picture does not look waxy. It needs DFTTest (see above) and numpy, runs at about 29 fps on SD, and shows when paused and on export like the other motion denoisers. Check with `dotnet run --project VideotekaStudio.Tests -- --noise-profile-integration`.

`dotnet run --project VideotekaStudio.Tests -- --audio-denoise-integration` additionally validates denoised A1 audio through the complete video export, preserving its timing, gain and silence outside the clip. Normal tests verify noise attenuation, tonal detail, stereo independence, exact sample count, profile persistence and cache reuse.

Screenshot slots and YouTube thumbnail PNGs use the same video filter script as export: per-clip denoise/brightness/contrast/saturation, QTGMC, project framing/crop, output scaling/color matrix and FineSharp. A short source range retains temporal neighbours, while still output keeps 16-bit 4:4:4 until PNG conversion. The composer's divider/watermark and per-image placement are applied afterwards. Processed frames are cached in `.tools/cache/processed-stills` using source metadata, timestamp and processing settings.

Project version 13 stores saturation (default 100%) alongside stable clip identities and screenshot processing snapshots. Opening the thumbnail composer refreshes existing slots from their current source clips, including older project screenshots; deleted clips retain the saved processing snapshot. Clip identities distinguish differently graded uses of the same source file and follow the source frame after splitting. Capturing/refreshing a filtered still may take a few seconds and reports its processing stage. `dotnet run --project VideotekaStudio.Tests -- --screenshot-processing-integration` checks actual graded/cropped/denoised PNG pixels, final thumbnail composition, cache reuse and saved clip association.

The local components are QSVEncC 8.33, VapourSynth R80, BestSource, MVTools, fmtconv, RemoveGrain, znedi3, EEDI3m, TemporalSoften2, havsfunc, mvsfunc, vsutil, and FineSharp. They come from prebuilt release packages or Python scripts. On this machine the full VapourSynth → Intel QSV pipeline was tested with both HEVC and AV1.

Live Capture requires `ffmpeg`, `ffplay`, `v4l2-ctl`, and `pactl` on Linux. Select a V4L2 input, one of its advertised format/resolution/frame-rate modes, and an audio source (or No audio). The most recent device, mode, audio source, gain, and monitoring choices are restored when still available. The live preview starts automatically. Compressed MJPEG/H.264/HEVC input is recorded without video re-encoding; supported raw input is encoded with Intel VAAPI H.264. The preview shows its measured display frame rate; this can be lower than the selected input frame rate if the device or system cannot deliver every frame. Input gain attenuates recorded and monitored audio, and Listen to selected audio is optional. Stop finalizes a temporary MKV and opens a Save dialog, while keeping Live Capture open. Saving immediately imports the recording, after which another recording can be started. Close only closes the capture window; it is unavailable while recording, finalizing or saving. If you cancel the dialog, the file remains in the temporary captures folder and Save Recording can be used again. A saved recording is imported into the Media Pool and appended after the existing timeline clips without moving them.

## Default Balanced export

- QTGMC `Medium`, TFF, SourceMatch 2, Sharpness 0.15
- Spline36 1440×1080, without an explicit color-matrix conversion
- FineSharp mode 3, strength 2.5, equalization 1.0
- Intel QSVEncC HEVC Main, high quality, CQP 23
- 8-bit YUV 4:2:0; high-bit-depth and 4:2:2 sources keep their precision through the filters, then Spline36 chroma conversion and error-diffusion dithering normalize the raw input sent to QSV

Trimming happens before QTGMC processing, so only the selected portion of each source clip is processed.

## Project files

Project files use the human-readable `.vtsp` JSON format. They reference the original media instead of embedding or copying large video files. Keep source media at the same paths when moving a project between sessions. If files are missing, the project still opens and reports how many media files could not be found. Projects saved as `.srop` before the rename still open; Save keeps their path, Save As suggests `.vtsp`. Settings from the old `StaxRipOff` configuration folder are moved to `VideotekaStudio` on first start.

Watermark and thumbnail appearance preferences are saved automatically in the application configuration folder (`VideotekaStudio/thumbnail.json`). The latest preferences take priority when opening another project. On first use, existing project settings seed these preferences. Screenshot sources, order, pan, and zoom remain in each project file.

Clip color controls include saturation from 0% (grayscale) through 100% (original) to 200%, applied immediately in preview and included in export, screenshots, project saving and undo/redo. Audio gain uses a full-width slider. VU meters use absolute source sample peaks plus clip gain on a −60 to 0 dBFS scale, amber at −6 dBFS and red at 0 dBFS; only the drawn waveform is normalized. Copy Export Settings produces a concise summary of output, active processing, framing, watermark placement and each clip’s color, denoise, gain and sync settings. It omits full paths, tool internals, noise-profile data and trim timestamps; values use at most two decimal places.

Output processing switches: “Watermark on output” hides the video watermark in preview and export while retaining its image and placement. “Enable QTGMC deinterlace” is off for new projects; Off retains the source frame rate, while On runs QTGMC at twice the source frame rate. Both switches are stored in version 14 projects and undo/redo history. Older projects retain QTGMC until it is explicitly disabled. Thumbnail watermark composition remains independent.

The manual BT.601 → BT.709 conversion option has been removed; resizing no longer performs that conversion, including for older saved projects. Color adjustments and still-image RGB conversion use the source SD/HD matrix assumption.

On the startup recent-project cards, hovering (or keyboard focus) reveals a PNG trash icon in the upper-right corner. Removing an entry updates both startup cards and File → Recent Projects and clears its cached preview; the project file and media are kept. Missing projects can be removed too, and reopening a removed project adds it back.

Thumbnail Composer has its own Watermark checkbox, independent of the video export switch. Disabling it hides the watermark in the thumbnail preview and omits it from the exported PNG while retaining its image, crop and placement. The choice is remembered with thumbnail preferences and version 16 project/history snapshots.

Thumbnail images support 10–300% zoom using the mouse wheel or the selected-image Zoom slider. Images smaller than their region are placed on black and remain draggable. Preview and PNG export use the same framing; zoom and position are retained with each screenshot in project/history snapshots. Reset Selected restores centered 100% framing.

AI upscale (optional): choose “Real-ESRGAN · General” in the Upscale inspector, set AI strength (start with 30–50% for VHS) and leave the backend on Auto (Intel GPUs use OpenVINO) with GPU index 0 for a single GPU. The installed General model runs on progressive frames after optional QTGMC, runs after the selected FineSharp/color settings and blends with the standard resize at the target resolution. It is included in video export and processed thumbnails; timeline playback keeps the fast standard preview. “Export 10s test from playhead” exports only the next 10 seconds, clipped at timeline end, with the current settings/audio/watermark and without changing the edit. Progress/ETA and Cancel use the normal export flow. Backend/model/strength/GPU settings persist in version 19 projects, new-project defaults and undo/redo. The model works per frame, so check motion/text for flicker. Install on another Linux x86-64 machine with `python3 tools/install-ai-upscale.py`; dependency provenance and licenses are in `third-party/ai-upscale`. GPU checks: `dotnet run --project VideotekaStudio.Tests -- --ai-upscale-integration`.

Export performance and defaults (project version 18): export controls are saved
with each project. Their last values also persist in `export.json` for new projects
and app restarts; the first launch after upgrading can seed them from the most
recent saved project. Crop and clip gain/color/denoise remain project/clip state.
Video renders are grouped by V1 changes rather than A1 boundaries. Audio runs are
composed independently in PCM and encoded once to AAC before muxing, preserving
source In/shift/gain/denoise and silent gaps. This removes repeated video renders
at audio edits, including subframe A1 endings. Source packet timestamps and
completed BestSource index subtrees are reused from a file-identity cache; changing
source size or modification time invalidates them. Renderers use private working
index copies. Known-CFR prepared intermediates skip the packet scan entirely.
RF/SMDegrain exports can read confirmed CFR FFV1 directly, avoiding the initial
lossless source copy; VFR/other codecs and interactive stills keep bounded decoding.

“GPU interpolation (Vulkan)” uses NNEDI3 Vulkan for QTGMC's interpolation and
SourceMatch interpolators. Motion analysis stays on CPU. It is optional and does
not silently reduce the selected QTGMC preset or SourceMatch level. Install its
pinned runtime with `python3 tools/install-qtgmc-gpu.py`; see `third-party/qtgmc-gpu`.
“Sharpen before upscale (faster)” moves FineSharp to source resolution and changes
the scale of sharpening, so existing projects retain their previous order unless
you enable it. AI upscale always runs after FineSharp and color corrections,
with watermark composition/encoding afterwards.

GPU benchmark: `dotnet run --project VideotekaStudio.Tests -- --export-performance-integration /path/to/project.vtsp`.
It renders four seconds of a copied source sample with real QSV AV1, compares
CPU/GPU NNEDI3 and sharpening order, and saves timings, movies, stills and SSIM
under `test-results/export-performance`. It does not edit the source project.

Timeline magnet (N) also snaps ruler/playhead scrubbing to the nearest V1/A1
clip start or end using the same 8-pixel zoom-dependent tolerance. Moving or
trimming another clip can then snap to that stationary playhead. Disabling the
magnet restores free scrubbing. During playhead dragging, holding the pointer
within 32 pixels of either track edge scrolls continuously, with speed increasing
toward the edge. Release, capture loss or detaching the timeline stops scrolling.
Zoom and the existing scroll range, including space past the final clip, are kept.

AI performance on Intel Arc: Auto now uses OpenVINO GPU FP16 instead of NCNN
Vulkan FP32. It uses the same Real-ESRGAN weights, full SD input resolution and
output size; lower blend strength still does not skip inference. Compiled models
are cached between exports. Larger inputs use tiles bounded to 768px. The old
Vulkan backend remains an explicit compatibility option. Missing/unsupported
OpenVINO GPU support reports an error rather than silently switching to CPU or
the old slow path. The inspector, export progress and copied settings name the
actual backend. See `test-results/ai-performance/README.md` for verified full
pipeline timings and picture comparison, and `third-party/ai-upscale` for runtime
provenance/licenses. The existing timeline preview remains unchanged.
