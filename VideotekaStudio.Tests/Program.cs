using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;
using Avalonia.Controls;
using Avalonia.Input;

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

if (args.Length >= 2 && args[0] == "--export-performance-integration")
{
    await ExportPerformanceChecks.RunAsync(args[1]);
    return;
}
if (args.Contains("--audio-denoise-benchmark"))
{
    await AudioDenoiseChecks.RunBenchmarkAsync();
    return;
}
if (args.Length >= 2 && args[0] == "--export-project-sample")
{
    await ExportProjectSampleChecks.RunAsync(args[1], args.Length > 2 ? args[2] : null);
    return;
}
if (args.Length >= 4 && args[0] == "--processed-still-sample")
{
    var project = await new ProjectFileService().LoadAsync(args[1]);
    var clip = project.TimelineClips.First(clip => clip.HasVideo);
    var media = await new FfprobeService().ProbeAsync(clip.SourcePath);
    var settings = project.ExportSettings;
    settings.Denoise = args.Length > 4 ? Enum.Parse<Hqdn3dPreset>(args[4]) : clip.Denoise;
    settings.Brightness = clip.Brightness; settings.Contrast = clip.Contrast; settings.Saturation = clip.Saturation;
    await new ExportService().RenderStillAsync(media, double.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture),
        settings, args[3], CancellationToken.None,
        new ExportProgressMonitor.Forward(value => Console.WriteLine(value.Status + " · " + value.Detail)));
    Console.WriteLine("PROCESSED STILL: " + args[3]);
    return;
}
if (args.Length >= 5 && args[0] == "--denoise-sample")
{
    var media = await new FfprobeService().ProbeAsync(args[1]);
    var start = double.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture);
    var duration = double.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture);
    var preset = Enum.Parse<Hqdn3dPreset>(args[4]);
    var output = args.Length > 5 ? args[5] : Path.Combine(Path.GetTempPath(), $"videoteka-{preset}-{Guid.NewGuid():N}.mkv");
    var timer = System.Diagnostics.Stopwatch.StartNew();
    var result = await Hqdn3dService.PrepareAsync(media, start, duration, preset, output, CancellationToken.None,
        progress: new ExportProgressMonitor.Forward(value => Console.WriteLine($"PROGRESS {value.Percent:0.0}% · {value.Status} · {value.Detail}")));
    Console.WriteLine($"DENOISED: {output}; {result.DurationSeconds:0.000}s, {result.FramesPerSecond:0.###}fps, {result.FieldOrder}; processing {timer.Elapsed.TotalSeconds:0.0}s");
    return;
}

await LineTbcChecks.RunAsync(args.Contains("--line-tbc-integration"));
await ClipComponentChecks.RunAsync();
TimelineReorderChecks.Run();
await AudioTrackChecks.RunAsync(args.Contains("--audio-tracks-integration"));
await ExportOptimizationChecks.RunAsync();
TimelineScrubbingChecks.Run();
TimelineInsertionChecks.Run();
VideoColorChecks.Run();
CaptureAudioLevelChecks.Run();
await IntroEffectChecks.RunAsync();
await FrameAndLevelChecks.RunAsync();
await Hqdn3dChecks.RunAsync();
await ExportProgressChecks.RunAsync();
await AudioDenoiseChecks.RunAsync();
await UvrDenoiseChecks.RunAsync(args.Contains("--uvr-denoise-integration"));
await NoiseProfileChecks.RunAsync(args.Contains("--noise-profile-integration"));
await CensorChecks.RunAsync();
await DenoiseChunkChecks.RunAsync();
ClipSettingsChecks.Run();
await AudioDenoiseChecks.RunBenchmarkAsync(6);
await ScreenshotProcessingChecks.RunAsync(args.Contains("--screenshot-processing-integration"));
await MotionDenoiseChecks.RunAsync(args.Contains("--motion-denoise-integration"));
if (args.Contains("--motion-denoise-integration")) await TimelineOverlapChecks.RunAsync(motionDenoise: true);
if (args.Contains("--timeline-overlap-integration"))
{
    await TimelineOverlapChecks.RunAsync();
    await TimelineOverlapChecks.RunAsync(testRange: true);
}
if (args.Contains("--audio-denoise-integration")) await TimelineOverlapChecks.RunAsync(motionDenoise: true, audioDenoise: true);
if (args.Contains("--output-toggles-integration")) await TimelineOverlapChecks.RunAsync(deinterlace: false);
if (args.Contains("--intro-integration")) await TimelineOverlapChecks.RunAsync(intro: true);
if (args.Contains("--saturation-integration")) await TimelineOverlapChecks.RunAsync(motionDenoise: true, audioDenoise: true, desaturate: true);

var analogDeviceInfo = """
Driver Info:
    Card type : Geniatech OTG102
    Device Caps : 0x05200001
        Video Capture
Video Standard = 0x000000ff
    PAL-B/B1/G/H/I/D/D1/K
Format Video Capture:
    Width/Height : 720/576
    Pixel Format : 'YUYV' (YUYV 4:2:2)
Streaming Parameters Video Capture:
    Frames per second: 25.000 (25/1)
""";
var analogFormats = """
ioctl: VIDIOC_ENUM_FMT
    Type: Video Capture
    [0]: 'YUYV' (YUYV 4:2:2)
""";
Check(LiveCaptureDeviceService.ParseModes(analogFormats).Count == 0,
    "Analog driver fixture must reproduce a format list without enumerated sizes or intervals.");
var analogMode = LiveCaptureDeviceService.ParseCurrentMode(analogDeviceInfo);
Check(analogMode is { PixelFormat: "YUYV", FfmpegFormat: "yuyv422", Width: 720, Height: 576, Fps: 25 },
    "An analog capture card must use the active format and FPS rather than disappear from discovery.");
Check(LiveCaptureDeviceService.ParseCurrentMode(analogDeviceInfo.Replace("    Frames per second: 25.000 (25/1)", ""))?.Fps == 25,
    "PAL standard must provide the frame rate when streaming parameters omit FPS.");
var ntscInfo = analogDeviceInfo.Replace("PAL-B/B1/G/H/I/D/D1/K", "NTSC-M")
    .Replace("720/576", "720/480").Replace("    Frames per second: 25.000 (25/1)", "");
Check(Math.Abs(LiveCaptureDeviceService.ParseCurrentMode(ntscInfo)!.Fps - 30000d / 1001) < 1e-9,
    "NTSC fallback must use 29.97 fps rather than PAL's 25 fps.");
Check(LiveCaptureDeviceService.ParseCurrentMode(analogDeviceInfo.Replace("'YUYV'", "'TEST'")) is null,
    "Unknown pixel formats must not create unusable capture modes.");
var webcamFormats = """
    [0]: 'MJPG' (Motion-JPEG)
        Size: Discrete 640x480
            Interval: Discrete 0.033s (30.000 fps)
        Size: Discrete 1280x720
            Interval: Discrete 0.040s (25.000 fps)
""";
Check(LiveCaptureDeviceService.ParseModes(webcamFormats).Count == 2,
    "Existing webcam modes must still enumerate normally.");
// Windows: ffmpeg -list_devices / -list_options output from DirectShow.
var dshowDevices = LiveCaptureDeviceService.ParseDirectShowDevices("""
    [in#0 @ 0000026d6a4c2800] "USB Video" (video)
    [in#0 @ 0000026d6a4c2800]   Alternative name "@device_pnp_\\?\usb#vid_534d&pid_2109#global"
    [in#0 @ 0000026d6a4c2800] "LSVCam" (none)
    [in#0 @ 0000026d6a4c2800]   Alternative name "@device_sw_{860BB310}\LSVCam"
    [in#0 @ 0000026d6a4c2800] "Digital Audio Interface (USB Digital Audio)" (audio)
    [in#0 @ 0000026d6a4c2800]   Alternative name "@device_cm_{33D9A762}\wave_{97E6C9F4}"
    Error opening input file dummy.
    """);
Check(dshowDevices.Count == 3 && dshowDevices[0] is { Name: "USB Video", Video: true, Audio: false } &&
      dshowDevices[0].Moniker == @"@device_pnp_\\?\usb#vid_534d&pid_2109#global" &&
      dshowDevices[1] is { Video: false, Audio: false } && dshowDevices[2] is { Video: false, Audio: true },
    "DirectShow devices must keep their kind and moniker.");
var dshowModes = LiveCaptureDeviceService.ParseDirectShowModes("""
    [in#0 @ 0000022d37825dc0]  Pin "Capture" (alternative pin name "0")
    [in#0 @ 0000022d37825dc0]   vcodec=mjpeg  min s=1920x1080 fps=5 max s=1920x1080 fps=30
    [in#0 @ 0000022d37825dc0]   pixel_format=yuyv422  min s=720x576 fps=25 max s=720x576 fps=25
    [in#0 @ 0000022d37825dc0]   pixel_format=yuyv422  min s=720x576 fps=25 max s=720x576 fps=25
    [in#0 @ 0000022d37825dc0]   pixel_format=yuyv422  min s=720x480 fps=29.97 max s=720x480 fps=29.97
    [in#0 @ 0000022d37825dc0]   pixel_format=bgr24  min s=640x480 fps=1 max s=640x480 fps=29.97
    """);
Check(dshowModes.Select(mode => $"{mode.FfmpegFormat} {mode.Height} {mode.Fps:0.##} {mode.Interlaced}").SequenceEqual([
        "mjpeg 1080 30 False", "mjpeg 1080 29.97 False", "mjpeg 1080 25 False",
        "yuyv422 576 25 True", "yuyv422 480 29.97 True", "bgr24 480 29.97 False", "bgr24 480 25 False"]) &&
      dshowModes[0].CopyVideo && !dshowModes[3].CopyVideo,
    "DirectShow modes must offer the standard rates inside each range once, keep compressed/raw formats and mark SD PAL/NTSC as interlaced: " +
    string.Join(", ", dshowModes));
var grabberModes = LiveCaptureDeviceService.ParseDirectShowModes(
    "[in#0 @ 0]   vcodec=mjpeg  min s=640x480 fps=5 max s=640x480 fps=60.0002");
Check(grabberModes.Select(mode => mode.Fps).SequenceEqual([60, 60000d / 1001, 50, 30, 30000d / 1001, 25]),
    "A 5–60 fps grabber must offer 60 (not 60.0002) down to 25 fps: " + string.Join(", ", grabberModes));
Check(new CaptureVideoInput("@device_pnp_x", "USB Video", dshowModes).ToString() == "USB Video",
    "DirectShow monikers must not be shown in the input list.");
CaptureAudioInput[] dshowAudio = [new("No audio", true), new("Microphone (DroidCam Virtual Audio)"),
    new("Stereo Mix (Realtek(R) Audio)"), new("Microphone (Realtek(R) Audio)"), new("Microphone (USB2.0 MIC)")];
Check(LiveCaptureDeviceService.PreferredDirectShowAudio(dshowAudio)?.Name == "Microphone (USB2.0 MIC)" &&
      LiveCaptureDeviceService.PreferredDirectShowAudio(dshowAudio[..4])?.Name == "Microphone (Realtek(R) Audio)" &&
      LiveCaptureDeviceService.PreferredDirectShowAudio(dshowAudio[..3]) is null,
    "DirectShow audio must default to a USB input and never to a virtual microphone or loopback.");
Console.WriteLine("PASS: analog capture current-mode fallback, PAL/NTSC rates, unsupported formats, webcam and DirectShow mode and audio enumeration.");
Check(ExportToolPaths.VendorOf(@"C:\t\.tools\qsvencc\QSVEncC64.exe") == EncoderVendor.Intel &&
      ExportToolPaths.VendorOf("/t/.tools/nvencc/usr/bin/nvencc") == EncoderVendor.Nvidia &&
      ExportToolPaths.VendorOf(@"C:\t\.tools\vceencc\VCEEncC64.exe") == EncoderVendor.Amd &&
      ExportToolPaths.VendorOf("/tmp/cpu-encoder.py") == EncoderVendor.Intel,
    "The encoder vendor must follow the installed encoder's file name.");
Check(ExportService.EncoderPreset(EncoderVendor.Intel, "high") == "high" &&
      ExportService.EncoderPreset(EncoderVendor.Nvidia, "high") == "P6" && ExportService.EncoderPreset(EncoderVendor.Nvidia, "best") == "P7" &&
      ExportService.EncoderPreset(EncoderVendor.Amd, "high") == "slow" && ExportService.EncoderPreset(EncoderVendor.Amd, "fastest") == "fast",
    "QSVEncC quality names must map to NVEncC P1-P7 and VCEEncC presets.");
Check(LiveCaptureSession.GpuRawVideoEncoder(EncoderVendor.Intel).Contains("h264_qsv") &&
      LiveCaptureSession.GpuRawVideoEncoder(EncoderVendor.Nvidia).Contains("h264_nvenc") &&
      LiveCaptureSession.GpuRawVideoEncoder(EncoderVendor.Amd).Contains("h264_amf"),
    "Raw capture must record with the installed GPU's H.264 encoder.");
Console.WriteLine("PASS: encoder vendor detection, NVEncC/VCEEncC presets and capture H.264 encoder per GPU.");
var gpus = GpuService.Parse("""
    [Vulkan @ 000001d1676e7240] GPU listing:
    [Vulkan @ 000001d1676e7240]     0: Intel(R) Arc(TM) A750 Graphics (discrete) (0x56a1)
    [Vulkan @ 000001d1676e7240]     1: Ryzen 5 (integrated) (0x15c8)
    [Vulkan @ 000001d1676e7240]     2: llvmpipe (LLVM 17.0.6, 256 bits) (cpu) (0x0000)
    [Vulkan @ 000001d1676e7240]     3: NVIDIA GeForce RTX 4070 (discrete) (0x2786)
    [Vulkan @ 000001d1676e7240]     4: NVIDIA GeForce RTX 4070 (discrete) (0x2786)
    [Vulkan @ 000001d1676e7240] Device 0 selected: Intel(R) Arc(TM) A750 Graphics (discrete) (0x56a1)
    """, id => id switch
    {
        0x56a1 => (EncoderVendor.Intel, "Intel(R) Arc(TM) A750 Graphics"),
        0x15c8 => (EncoderVendor.Amd, "AMD Radeon 740M Graphics"),
        _ => (null, null)
    });
Check(gpus.Select(gpu => $"{gpu.VulkanIndex} {gpu.Name} {gpu.Vendor}").SequenceEqual([
        "0 Intel(R) Arc(TM) A750 Graphics Intel", "1 AMD Radeon 740M Graphics Amd",
        "3 NVIDIA GeForce RTX 4070 Nvidia", "4 NVIDIA GeForce RTX 4070 #2 Nvidia"]),
    "GPUs must keep their Vulkan index, take the system's name, skip CPU renderers and tell identical cards apart: " +
    string.Join(", ", gpus));
Console.WriteLine("PASS: export GPU listing by name and Vulkan index.");

if (args.Length == 1 && args[0] == "--capture-discovery")
{
    var discoveredVideo = await new LiveCaptureDeviceService().ListVideoInputsAsync();
    foreach (var video in discoveredVideo)
        Console.WriteLine($"CAPTURE: {video} · {string.Join(", ", video.Modes)}");
    Check(discoveredVideo.Any(video => video.Name.Contains("Geniatech", StringComparison.OrdinalIgnoreCase) &&
        video.Modes.Any(mode => mode.Width == 720 && mode.Height == 576 && mode.Fps == 25)),
        "Actual discovery must include the attached Geniatech card in PAL mode.");
    Console.WriteLine("PASS: actual Geniatech card discovered at 720x576, 25 fps.");
    return;
}

var viewport = new TimelineViewport();
viewport.SetContentDuration(600, fit: true);
viewport.Restore(590, 10);
viewport.ScrollTo(630);
Check(viewport.Start == 630, "Scrolling past the last clip must remain possible.");
var scrollRange = viewport.ScrollDuration;
viewport.SetContentDuration(580, fit: false);
Check(viewport.Start == 630 && viewport.VisibleDuration == 10,
    "Shortening the last clip must not move or zoom the viewport.");
Check(viewport.ScrollDuration == scrollRange, "Shortening a clip must not shrink the scrollbar range.");
viewport.SetContentDuration(620, fit: false);
Check(viewport.Start == 630 && viewport.VisibleDuration == 10,
    "Extending the last clip must not move or zoom the viewport.");
var anchor = viewport.Start + viewport.VisibleDuration * 0.4;
viewport.ZoomAt(2, 0.4);
Check(Math.Abs(viewport.Start + viewport.VisibleDuration * 0.4 - anchor) < 1e-9,
    "Zoom must preserve the time under the pointer.");
viewport.ScrollTo(-100);
Check(viewport.Start == 0, "Scrolling before timeline start must clamp to zero.");
viewport.ScrollTo(double.MaxValue);
Check(viewport.Start == viewport.ScrollDuration - viewport.VisibleDuration, "Scrollbar must stop at its upper bound.");
viewport.Restore(2000, 3);
Check(viewport.Start == 2000 && viewport.VisibleDuration == 3, "Saved views past the content must be restored.");
var reopened = new TimelineViewport();
reopened.SetContentDuration(100, fit: true);
reopened.Restore(2000, 1200);
Check(reopened.Start == 2000 && reopened.VisibleDuration == 1200,
    "Reopening a shortened project must retain a saved view wider than the new content.");
viewport.SetContentDuration(0.04, fit: true);
Check(viewport.Start == 0 && viewport.ScrollDuration >= 60, "A new timeline must reset navigation and retain empty scroll space.");

var wideRuler = TimelineRuler.Create(0, 600, 1000);
var detailedRuler = TimelineRuler.Create(0, 10, 1000);
var subsecondRuler = TimelineRuler.Create(12.3, 0.5, 1000);
Check(wideRuler.MajorInterval == 60 && detailedRuler.MajorInterval == 1 && subsecondRuler.MajorInterval == 0.05,
    "Ruler divisions must adapt from minutes to seconds to fractions of a second as zoom increases.");
Check(TimelineRuler.Create(0, 600, 400).MajorInterval > wideRuler.MajorInterval,
    "A narrower ruler must use wider divisions so labels remain readable.");
Check(subsecondRuler.Ticks.Where(tick => tick.IsMajor).All(tick => tick.Label.StartsWith("00:00:12.")),
    "Highly zoomed ruler labels must include milliseconds at the actual timeline time.");
var scrolledRuler = TimelineRuler.Create(13.2, 60, 1200);
var shiftedRuler = TimelineRuler.Create(14.2, 60, 1200);
Check(scrolledRuler.Ticks.All(tick => tick.Seconds >= 13.2 && tick.Seconds <= 73.2),
    "Ticks must stay inside the visible time range.");
Check(scrolledRuler.Ticks.First(tick => tick.IsMajor).Seconds == 15 &&
      shiftedRuler.Ticks.First(tick => tick.IsMajor).Seconds == 15,
    "Scrolling must move absolute time divisions rather than renumbering ticks from the left edge.");
Check(TimelineRuler.FormatTime(59.9996, 0.1) == "00:01:00.000" &&
      TimelineRuler.FormatTime(3600, 60) == "01:00:00",
    "Ruler labels must roll over correctly at minute and hour boundaries.");
var clickViewport = new TimelineViewport();
clickViewport.SetContentDuration(600, fit: true);
clickViewport.Restore(630, 20);
Check(clickViewport.TimeAtPixel(262, 12, 1000) == 635,
    "Clicking a scrolled, zoomed ruler must seek to the time under the pointer, including after the final clip.");
Check(clickViewport.TimeAtPixel(-100, 12, 1000) == 630 && clickViewport.TimeAtPixel(2000, 12, 1000) == 650,
    "Dragging outside the ruler must stop at the visible range edges.");
Console.WriteLine("PASS: adaptive ruler intervals, readable label spacing, absolute scrolled time, fractional labels, time rollover, and click-to-seek mapping.");

var snapTolerance = 20d / 1000 * 8;
Check(TimelineSnapping.SnapEdge(9.9, 10, snapTolerance, 0, 20, enabled: true) == 10,
    "A nearby trimmed edge must snap exactly to the stationary playhead.");
Check(TimelineSnapping.SnapEdge(9.9, 10, snapTolerance, 0, 20, enabled: false) == 9.9,
    "Disabling the magnet must allow free trimming near the playhead.");
Check(TimelineSnapping.SnapEdge(9.7, 10, snapTolerance, 0, 20, enabled: true) == 9.7,
    "Edges outside the screen-space snap distance must remain free.");
Check(TimelineSnapping.SnapEdge(9.99, 10, 0.1d / 1000 * 8, 0, 20, enabled: true) == 9.99,
    "High zoom must reduce the time tolerance so distant pixels do not snap.");
Check(TimelineSnapping.SnapEdge(9.8, 10, 1, 0, 9.9, enabled: true) == 9.8,
    "Snapping must not cross source limits or neighboring clips to reach the playhead.");
Check(TimelineSnapping.SnapMove(9.9, 4, 10, snapTolerance, 0, 20, enabled: true) == 10 &&
      TimelineSnapping.SnapMove(5.9, 4, 10, snapTolerance, 0, 20, enabled: true) == 6,
    "Moving a clip must snap either its start or its end to the playhead without resizing it.");
Check(TimelineSnapping.SnapMove(5.9, 4, 10, snapTolerance, 0, 5.95, enabled: true) == 5.9,
    "Move snapping must respect neighboring clip bounds.");
Check(TimelineSnapping.SnapMove(5.9, 4, 10, snapTolerance, 0, 20, enabled: false) == 5.9,
    "Disabling the magnet must also allow free clip movement.");
Console.WriteLine("PASS: playhead snapping for trim and move, magnet toggle, zoom-dependent tolerance, and source/neighbor constraints.");

var navigationMedia = new MediaInfo("/tmp/navigation-fixture.mkv", "navigation-fixture.mkv", 720, 576, 25, 10, "mpeg4", "progressive", "none");
var adjacentClips = new[]
{
    new ProjectClip(navigationMedia) { TimelineStart = 0, SourceIn = 0, SourceOut = 1 },
    new ProjectClip(navigationMedia) { TimelineStart = 1, SourceIn = 2, SourceOut = 3 },
    new ProjectClip(navigationMedia) { TimelineStart = 2, SourceIn = 4, SourceOut = 5 }
};
Check(TimelineNavigation.ClipAtPosition(adjacentClips, 0.96) == 0 &&
      TimelineNavigation.ClipAtPosition(adjacentClips, 1) == 1 &&
      TimelineNavigation.ClipAtPosition(adjacentClips, 2) == 2,
    "An exact shared boundary must select the next clip rather than restart the preceding one.");
for (var index = 0; index < adjacentClips.Length - 1; index++)
{
    var nextStart = adjacentClips[index + 1].TimelineStart;
    var resumedIndex = TimelineNavigation.ClipAtPosition(adjacentClips, nextStart);
    Check(resumedIndex == index + 1 && adjacentClips[resumedIndex].SourceIn == (index + 1) * 2,
        "Continuous playback must resume the next clip at its own source In point.");
}
Check(TimelineNavigation.ClipAtPosition(adjacentClips, 3) == -1,
    "The final end boundary must not select and repeat the last clip.");
adjacentClips[1].TimelineStart = 1.5;
Check(TimelineNavigation.ClipAtPosition(adjacentClips, 1.25) == -1,
    "A timeline gap must not be mistaken for the preceding clip.");
Console.WriteLine("PASS: adjacent-clip playback boundaries, next-clip source In points, final end, and gaps.");

var recentDirectory = Path.Combine(Path.GetTempPath(), "videoteka-recents-" + Guid.NewGuid());
Directory.CreateDirectory(recentDirectory);
try
{
    var recentService = new RecentProjectsService(recentDirectory);
    Check(recentService.Load().Count == 0, "A fresh install must have an empty recent list.");
    var firstProject = Path.Combine(recentDirectory, "first.srop");
    var secondProject = Path.Combine(recentDirectory, "second.srop");
    var projectFiles = new ProjectFileService();
    await projectFiles.SaveAsync(firstProject, new ProjectDocument { Name = "First project" });
    await projectFiles.SaveAsync(secondProject, new ProjectDocument { Name = "Second project" });
    recentService.Record(firstProject, "First project");
    recentService.Record(secondProject, "Second project");
    var restartedRecents = new RecentProjectsService(recentDirectory);
    Check(restartedRecents.Load().Select(project => project.Path).SequenceEqual(new[] { secondProject, firstProject }),
        "Recent projects must survive restart with the most recently used project first.");
    recentService.Record(Path.Combine(recentDirectory, "nested", "..", "first.srop"), "First project renamed");
    var reordered = recentService.Load();
    Check(reordered.Count == 2 && reordered[0].Path == firstProject && reordered[0].Name == "First project renamed",
        "Reopening an existing project must update its title and move it to the front without duplicates.");
    var thumbnail = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a4RsAAAAASUVORK5CYII=");
    recentService.SavePreview(firstProject, thumbnail);
    Check(File.ReadAllBytes(restartedRecents.PreviewPath(firstProject)).SequenceEqual(thumbnail),
        "A project preview must survive restart without decoding the source video again.");
    Check(recentService.PreviewPath(firstProject) != recentService.PreviewPath(secondProject),
        "Distinct project files must not share cached screenshots.");
    recentService.ClearPreview(firstProject);
    Check(!File.Exists(recentService.PreviewPath(firstProject)), "Removing all screenshots must remove the old recent preview.");
    recentService.SavePreview(firstProject, thumbnail);
    Check(recentService.Remove(Path.Combine(recentDirectory, "nested", "..", "first.srop")),
        "Removing a recent entry must accept the same canonical path as recording it.");
    Check(File.Exists(firstProject) && !File.Exists(recentService.PreviewPath(firstProject)) &&
          restartedRecents.Load().Select(project => project.Path).SequenceEqual(new[] { secondProject }),
        "Removing a recent must persist after restart, clear only its cached preview and preserve the actual project and other recents.");
    Check(!recentService.Remove(firstProject), "Repeated removal must be harmless.");
    File.Delete(secondProject);
    Check(recentService.Load().Any(project => project.Path == secondProject) && !File.Exists(secondProject),
        "Missing recent files must remain identifiable so the UI can mark them unavailable.");
    Check(recentService.Remove(secondProject) && restartedRecents.Load().Count == 0,
        "Missing project cards must also be removable, including the last entry.");
    recentService.Record(firstProject, "First project reopened");
    Check(restartedRecents.Load().Single().Path == firstProject, "Opening a removed project must add it to recents again.");
    for (var index = 0; index < 20; index++)
        recentService.Record(Path.Combine(recentDirectory, $"project-{index}.srop"), $"Project {index}");
    Check(recentService.Load().Count == RecentProjectsService.MaximumProjects &&
          recentService.Load()[0].Name == "Project 19", "The recent list must be bounded and keep the newest entries.");
    File.WriteAllText(Path.Combine(recentDirectory, "recent-projects.json"), "invalid json");
    Check(recentService.Load().Count == 0, "Invalid recent metadata must recover safely.");
}
finally { Directory.Delete(recentDirectory, recursive: true); }
Console.WriteLine("PASS: persisted recent projects, ordering, deduplication, updated titles, screenshot cache, missing files, history limit, and invalid metadata.");

var shortcutRoot = new Grid();
var focusedButton = new Button();
shortcutRoot.Children.Add(focusedButton);
var transportActions = new List<TransportAction>();
var textFocused = false;
var fullscreen = false;
var unexpectedClicks = 0;
focusedButton.Click += (_, _) => unexpectedClicks++;
using (var router = new TransportShortcutRouter(shortcutRoot, _ => textFocused, () => fullscreen, action =>
{
    transportActions.Add(action);
    if (action == TransportAction.ToggleFullscreen) fullscreen = !fullscreen;
    if (action == TransportAction.ExitFullscreen) fullscreen = false;
}))
{
    var spaceDown = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space };
    focusedButton.RaiseEvent(spaceDown);
    focusedButton.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space });
    focusedButton.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Space });
    Check(spaceDown.Handled && transportActions.SequenceEqual(new[] { TransportAction.PlayPause }) && unexpectedClicks == 0,
        "Space over a button must toggle playback exactly once and must not activate the focused button.");
    textFocused = true;
    var textSpace = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space };
    shortcutRoot.RaiseEvent(textSpace);
    Check(!textSpace.Handled && transportActions.Count == 1, "Typing Space in an input must remain native text input.");
    textFocused = false;
    focusedButton.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F, KeyModifiers = KeyModifiers.Control });
    focusedButton.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.F, KeyModifiers = KeyModifiers.Control });
    Check(fullscreen, "Ctrl+F must enter fullscreen from a focused button.");
    focusedButton.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space });
    focusedButton.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Space });
    Check(transportActions.Count(action => action == TransportAction.PlayPause) == 2, "Space must also control playback in fullscreen.");
    focusedButton.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
    focusedButton.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Escape });
    Check(!fullscreen, "Escape must exit fullscreen.");
    focusedButton.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F11 });
    focusedButton.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.F11 });
    Check(fullscreen, "F11 must also toggle fullscreen.");
    focusedButton.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.P });
    focusedButton.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.P });
    focusedButton.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.P });
    Check(!fullscreen, "P must exit fullscreen once even when the key repeats.");
    focusedButton.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.P });
    focusedButton.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.P });
    Check(fullscreen, "P must enter fullscreen again after releasing the key.");
    textFocused = true;
    var typedP = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.P };
    shortcutRoot.RaiseEvent(typedP);
    Check(!typedP.Handled && fullscreen, "P in a text field must type normally without changing fullscreen.");
    router.ResetPressedKeys();
}
Check(TransportShortcuts.Resolve(Key.Space, KeyModifiers.Control, false, false) == TransportAction.None,
    "Modified Space combinations must not accidentally toggle playback.");
Check(TransportShortcuts.Resolve(Key.F, KeyModifiers.Control, true, false) == TransportAction.None,
    "Fullscreen shortcuts must not override a focused text editor.");
Console.WriteLine("PASS: actual tunneled key routing, Space over buttons, key-repeat suppression, text-input focus, fullscreen shortcuts, and Escape.");

var history = new EditHistory<string>(state => state, capacity: 3);
history.Reset("original");
history.Record("trimmed");
history.Record("split");
history.Record("deleted");
Check(history.Undo() == "split" && history.Undo() == "trimmed", "Undo must restore edits in reverse order.");
Check(history.Redo() == "split", "Redo must reapply the undone edit.");
history.Record("split");
Check(history.CanRedo, "Unchanged state and navigation must not erase redo.");
history.Record("moved");
Check(!history.CanRedo && history.Undo() == "split", "A new edit must discard the redo branch.");
history.Reset("new project");
Check(!history.CanUndo && !history.CanRedo, "Project changes must reset both stacks.");
for (var i = 0; i < 5; i++) history.Record($"edit {i}");
var undoCount = 0;
while (history.CanUndo) { history.Undo(); undoCount++; }
Check(undoCount == 3, "History must respect its memory limit.");

Console.WriteLine("PASS: stable timeline scroll/zoom, space beyond clips, saved viewport, undo/redo ordering, branching, reset, and history limit.");

var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var latestCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var requests = new List<int>();
var activeRequests = 0;
using (var worker = new LatestRequestWorker<int>(async (request, token) =>
{
    Check(Interlocked.Increment(ref activeRequests) == 1, "Scrub requests must not decode concurrently.");
    try
    {
        if (request == 1)
        {
            firstStarted.SetResult();
            await releaseFirst.Task.WaitAsync(token);
        }
        requests.Add(request);
        if (request == 100) latestCompleted.SetResult();
    }
    finally { Interlocked.Decrement(ref activeRequests); }
}))
{
    worker.Request(1);
    await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
    for (var request = 2; request <= 100; request++) worker.Request(request);
    releaseFirst.SetResult();
    await latestCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Check(requests.SequenceEqual(new[] { 1, 100 }),
        "Continuous movement must produce the active frame, skip stale requests, and then show the latest frame.");
}

var canceledStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var restarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
using (var worker = new LatestRequestWorker<int>(async (request, token) =>
{
    if (request == 1)
    {
        canceledStarted.SetResult();
        await Task.Delay(Timeout.Infinite, token);
    }
    else restarted.SetResult();
}))
{
    worker.Request(1);
    await canceledStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
    worker.Cancel();
    worker.Request(2);
    await restarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
}
Console.WriteLine("PASS: continuous scrub input stays responsive, obsolete requests are skipped, and canceled workers restart.");

if (args.Length == 2 && args[0] == "--preview-source")
{
    // Optional integration check with a generated 720x576 video fixture.
    using var preview = new PreviewPlayer();
    var frames = new System.Collections.Concurrent.ConcurrentQueue<PreviewFrameEventArgs>();
    var finalFrame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var timer = System.Diagnostics.Stopwatch.StartNew();
    TimeSpan? firstFrameTime = null;
    var expectedSize = PreviewPlayer.PreviewSize(720, 576);
    preview.FrameReady += (_, frame) =>
    {
        firstFrameTime ??= timer.Elapsed;
        frames.Enqueue(frame);
        if (frame.PositionSeconds == 2.4 && frame.Width == expectedSize.Width && frame.Height == expectedSize.Height)
            finalFrame.TrySetResult();
    };
    using var worker = new LatestRequestWorker<(double Position, bool Quick)>((request, token) =>
        preview.ShowFrameAsync(args[1], request.Position, 720, 576, token, request.Quick));
    worker.Failed += exception => finalFrame.TrySetException(exception);
    for (var i = 0; i < 60; i++)
    {
        worker.Request((i * 0.04, true));
        await Task.Delay(10);
    }
    var dragDuration = timer.Elapsed;
    worker.Request((2.4, false));
    await finalFrame.Task.WaitAsync(TimeSpan.FromSeconds(10));
    Check(firstFrameTime is { } elapsed && elapsed < dragDuration,
        "Real FFmpeg decoding must display a frame before continuous dragging stops.");
    Check(frames.Count >= 2 && frames.All(frame => frame.IsStillFrame && frame.SourcePath == args[1]),
        "Scrubbing must produce identified still frames, without playback updates.");
    Check(frames.Last().PositionSeconds == 2.4 && frames.Last().Width == expectedSize.Width,
        "Releasing the playhead must produce the exact final target in full preview quality.");
    using var canceled = new CancellationTokenSource();
    canceled.Cancel();
    try
    {
        await preview.ShowFrameAsync(args[1], 0, 720, 576, canceled.Token);
        throw new Exception("Canceled seek was still executed.");
    }
    catch (OperationCanceledException) { }
    Console.WriteLine($"PASS: FFmpeg displayed {frames.Count} frames during a {dragDuration.TotalMilliseconds:0} ms drag; first frame at {firstFrameTime?.TotalMilliseconds:0} ms; final frame restored full preview quality.");
    using var activeCancellation = new CancellationTokenSource();
    var activeSeek = preview.ShowFrameAsync(args[1], 1, 720, 576, activeCancellation.Token);
    activeCancellation.Cancel();
    try
    {
        await activeSeek.WaitAsync(TimeSpan.FromSeconds(5));
        throw new Exception("An active canceled seek was not canceled.");
    }
    catch (OperationCanceledException) { }
    var finishedNaturally = false;
    preview.PlaybackFinished += (_, finished) => finishedNaturally = finished.CompletedNormally;
    await preview.PlayAsync(args[1], 0, 0.24, 25, 720, 576, []).WaitAsync(TimeSpan.FromSeconds(5));
    Check(finishedNaturally && !preview.IsPlaying && frames.Any(frame => !frame.IsStillFrame),
        "Normal playback must still deliver playback frames and signal completion after scrubbing.");
    Console.WriteLine("PASS: active FFmpeg seeks cancel cleanly, and normal playback still works after scrubbing.");
    var actualMedia = new MediaInfo(args[1], Path.GetFileName(args[1]), 720, 576, 25, 5, "mpeg4", "progressive", "none");
    var playbackClips = new[]
    {
        new ProjectClip(actualMedia) { TimelineStart = 0, SourceIn = 0, SourceOut = 0.12 },
        new ProjectClip(actualMedia) { TimelineStart = 0.12, SourceIn = 0.4, SourceOut = 0.52 }
    };
    var priorFrames = frames.Count;
    var playingIndex = 0;
    var playedIndices = new List<int>();
    while (playingIndex >= 0)
    {
        var clip = playbackClips[playingIndex];
        playedIndices.Add(playingIndex);
        Check(playedIndices.Count <= playbackClips.Length, "Playback must not restart a clip at a shared boundary.");
        await preview.PlayAsync(args[1], clip.SourceIn, clip.SourceOut, 25, 720, 576, []).WaitAsync(TimeSpan.FromSeconds(5));
        playingIndex = TimelineNavigation.ClipAtPosition(playbackClips, clip.TimelineStart + clip.Duration);
    }
    var sequenceFrames = frames.Skip(priorFrames).ToArray();
    Check(playedIndices.SequenceEqual(new[] { 0, 1 }) && sequenceFrames.Any(frame => frame.PositionSeconds >= 0.4),
        "Real FFmpeg playback must advance to clip two and display frames from its source In point.");
    Console.WriteLine("PASS: real FFmpeg playback advanced from the first clip to the second without restarting the first.");
}
