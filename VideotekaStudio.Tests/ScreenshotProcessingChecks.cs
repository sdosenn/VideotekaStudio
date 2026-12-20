using System.Diagnostics;
using System.Text.Json;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

internal static class ScreenshotProcessingChecks
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static async Task<byte[]> Run(string executable, params string[] arguments)
    {
        var info = new ProcessStartInfo(executable) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in arguments) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var errors = process.StandardError.ReadToEndAsync(); using var data = new MemoryStream();
        await process.StandardOutput.BaseStream.CopyToAsync(data); await process.WaitForExitAsync();
        Check(process.ExitCode == 0, await errors); return data.ToArray();
    }

    public static async Task RunAsync(bool integration)
    {
        var media = new MediaInfo("same.mkv", "same", 128, 96, 25, 10, "ffv1", "tb", "No audio");
        var first = new ProjectClip(media) { SourceOut = 5, Brightness = -.2 };
        var second = new ProjectClip(media) { SourceOut = 5, Brightness = .2 };
        var screenshot = new ProjectScreenshot { SourcePath = media.Path, PositionSeconds = 2, ClipId = second.Id,
            Processing = new ExportSettings { Brightness = .2, Contrast = .7, Denoise = Hqdn3dPreset.RfStrong } };
        Check(ScreenshotProcessing.Resolve(screenshot, [first, second]) == second,
            "Two differently graded clips from the same source must retain the captured clip association.");
        second.SourceOut = 1;
        var right = new ProjectClip(media) { SourceIn = 1, SourceOut = 5 };
        Check(ScreenshotProcessing.Resolve(screenshot, [second, right]) == right, "A screenshot must follow its source frame after splitting a clip.");
        var restored = JsonSerializer.Deserialize<ProjectScreenshot>(JsonSerializer.Serialize(screenshot))!;
        Check(restored.ClipId == second.Id && restored.Processing is { Brightness: .2, Contrast: .7, Denoise: Hqdn3dPreset.RfStrong },
            "Project/history snapshots must preserve screenshot processing and clip identity.");
        var disabledWatermark = new ThumbnailWatermarkLayout { Enabled = false, HeightScale = 1.2, VerticalOffset = .1 };
        Check(!disabledWatermark.Clone().Enabled && JsonSerializer.Deserialize<ThumbnailWatermarkLayout>("{}")!.Enabled,
            "Thumbnail watermark visibility must survive layout copies and default to enabled for older settings.");
        var projectState = new ProjectDocument { ThumbnailWatermarkEnabled = false };
        Check(!JsonSerializer.Deserialize<ProjectDocument>(JsonSerializer.Serialize(projectState))!.ThumbnailWatermarkEnabled,
            "Project/history snapshots must retain thumbnail watermark visibility independently of video watermark settings.");
        if (!integration) return;
        Avalonia.Skia.SkiaPlatform.Initialize();
        var directory = Path.Combine(Path.GetTempPath(), "videoteka-still-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory); var cached = new List<string>();
        try
        {
            var source = Path.Combine(directory, "noisy.mkv");
            await Run(VideotekaStudio.App.Models.ExportToolPaths.Ffmpeg, "-v", "error", "-f", "lavfi", "-i",
                "color=red:s=128x96:r=25:d=1.2,drawbox=x=64:y=0:w=64:h=96:color=blue:t=fill,noise=alls=20:allf=t+u,format=yuv422p10le,setfield=tff",
                "-c:v", "ffv1", source);
            var settings = new ExportSettings { EnableDeinterlace = true, OutputWidth = 160, OutputHeight = 128, CropLeft = .5, CropWidth = .5,
                Brightness = .1, Contrast = .5, Denoise = Hqdn3dPreset.RfStrong,
                QtgmcPreset = "Fast", SourceMatch = 0, EnableFineSharp = false };
            var shot = new ProjectScreenshot { SourcePath = source, PositionSeconds = .4, Processing = settings };
            var service = new ScreenshotService();
            var processed = await service.GetProcessedFramePathAsync(shot, CancellationToken.None); cached.Add(processed);
            var reused = await service.GetProcessedFramePathAsync(shot, CancellationToken.None);
            Check(processed == reused, "The composer and PNG export must share the same processed frame cache.");
            var baselineSettings = JsonSerializer.Deserialize<ExportSettings>(JsonSerializer.Serialize(settings))!;
            baselineSettings.Denoise = Hqdn3dPreset.Off;
            var baseline = await service.GetProcessedFramePathAsync(new ProjectScreenshot
                { SourcePath = source, PositionSeconds = .4, Processing = baselineSettings }, CancellationToken.None); cached.Add(baseline);
            async Task<byte[]> Rgb(string path) => await Run(VideotekaStudio.App.Models.ExportToolPaths.Ffmpeg, "-v", "error", "-i", path, "-frames:v", "1", "-pix_fmt", "rgb24", "-f", "rawvideo", "pipe:1");
            var pixels = await Rgb(processed);
            Check(pixels.Length == 160 * 128 * 3, "Processed screenshot must use the export canvas size.");
            var pixel = (64 * 160 + 80) * 3;
            Check(Math.Abs(pixels[pixel] - 89) < 16 && Math.Abs(pixels[pixel + 1] - 89) < 16 && Math.Abs(pixels[pixel + 2] - 217) < 16,
                $"Screenshot must crop to blue and apply RGB brightness/contrast (got {pixels[pixel]},{pixels[pixel+1]},{pixels[pixel+2]}).");
            double Variance(byte[] image)
            {
                var values = Enumerable.Range(32, 64).SelectMany(y => Enumerable.Range(32, 96).Select(x => (double)image[(y * 160 + x) * 3 + 1])).ToArray();
                var mean = values.Average(); return values.Average(value => Math.Pow(value - mean, 2));
            }
            var originalVariance = Variance(await Rgb(baseline)); var denoisedVariance = Variance(pixels);
            Console.WriteLine($"Processed still noise variance: {denoisedVariance:0.000} vs same grade without denoise {originalVariance:0.000}");
            Check(denoisedVariance < originalVariance * .85, "Full-quality still rendering must actually apply temporal/spectral denoise.");
            var output = Path.Combine(directory, "thumbnail.png");
            await service.ExportYouTubeAsync([shot], output, null, 1, null, new(), CancellationToken.None);
            var thumbnail = await Rgb(output); var middle = (540 * 1920 + 960) * 3;
            Check(thumbnail.Length == 1920 * 1080 * 3 && Math.Abs(thumbnail[middle] - pixels[pixel]) < 8 &&
                Math.Abs(thumbnail[middle + 2] - pixels[pixel + 2]) < 8,
                "Final YouTube PNG must composite the processed still rather than re-read the untreated source.");
            var watermarkPath = Path.Combine(directory, "watermark.png");
            await Run(VideotekaStudio.App.Models.ExportToolPaths.Ffmpeg, "-v", "error", "-f", "lavfi", "-i", "color=red:s=160x20", "-frames:v", "1", watermarkPath);
            var withWatermark = Path.Combine(directory, "watermarked-thumbnail.png");
            await service.ExportYouTubeAsync([shot], withWatermark, null, 1, watermarkPath, new(), CancellationToken.None);
            var marked = await Rgb(withWatermark);
            var bottom = (1000 * 1920 + 960) * 3;
            Check(marked[bottom] > 200 && marked[bottom + 2] < 30, "Enabled thumbnail watermark must reach the exported PNG.");
            var withoutWatermark = Path.Combine(directory, "unwatermarked-thumbnail.png");
            await service.ExportYouTubeAsync([shot], withoutWatermark, null, 1, watermarkPath, disabledWatermark, CancellationToken.None);
            Check((await Rgb(withoutWatermark)).SequenceEqual(thumbnail),
                "Disabling the watermark must produce exactly the unwatermarked thumbnail even while its image and layout remain loaded.");
            var preferences = new ThumbnailPreferencesService(Path.Combine(directory, "thumbnail.json"));
            preferences.Save(new() { WatermarkLayout = disabledWatermark });
            Check(preferences.Load()!.WatermarkLayout is { Enabled: false, HeightScale: 1.2, VerticalOffset: .1 },
                "The latest thumbnail watermark switch and placement must persist across app restarts and projects.");
            var graySettings = JsonSerializer.Deserialize<ExportSettings>(JsonSerializer.Serialize(settings))!;
            graySettings.Saturation = 0;
            var grayShot = new ProjectScreenshot { SourcePath = source, PositionSeconds = .4, Processing = graySettings };
            var grayPath = await service.GetProcessedFramePathAsync(grayShot, CancellationToken.None); cached.Add(grayPath);
            var gray = await Rgb(grayPath);
            Check(Math.Abs(gray[pixel] - gray[pixel + 1]) <= 1 && Math.Abs(gray[pixel] - gray[pixel + 2]) <= 1 && Math.Abs(gray[pixel] - 98) < 16,
                "Shared VapourSynth processing must apply the same luminance-preserving saturation formula as cached RGB preview.");
            var grayOutput = Path.Combine(directory, "gray-thumbnail.png");
            await service.ExportYouTubeAsync([grayShot], grayOutput, null, 1, null, new(), CancellationToken.None);
            var grayThumbnail = await Rgb(grayOutput);
            Check(Math.Abs(grayThumbnail[middle] - grayThumbnail[middle + 2]) <= 1,
                "Saturation changes must invalidate the screenshot cache and reach the final thumbnail PNG.");
            // A split moved to 75%: the first (blue) image now reaches x = 1200, which is past the default middle.
            var splitOutput = Path.Combine(directory, "split-thumbnail.png");
            await service.ExportYouTubeAsync([shot, grayShot], splitOutput, null, 1, null, new(), CancellationToken.None, [.75]);
            var split = await Rgb(splitOutput); var moved = (540 * 1920 + 1200) * 3; var past = (540 * 1920 + 1600) * 3;
            Check(split[moved + 2] - split[moved] > 60 && Math.Abs(split[past] - split[past + 2]) <= 2,
                "A moved thumbnail split must move the boundary between the images in the exported PNG.");
            Console.WriteLine("PASS: processed screenshot/YouTube PNG uses shared QTGMC/crop/color/denoise pipeline, retains full chroma, matches graded pixels and reuses cache.");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
            foreach (var path in cached) if (File.Exists(path)) File.Delete(path);
        }
    }
}
