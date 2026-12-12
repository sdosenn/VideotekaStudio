using System.Diagnostics;
using System.Text.Json;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

internal static class AiUpscalePerformanceChecks
{
    private static async Task<byte[]> Run(string tool, params string[] args)
    {
        var info = new ProcessStartInfo(tool) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var errors = process.StandardError.ReadToEndAsync();
        using var output = new MemoryStream();
        await process.StandardOutput.BaseStream.CopyToAsync(output);
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new Exception(await errors);
        return output.ToArray();
    }

    public static async Task RunAsync(string projectPath)
    {
        var project = await new ProjectFileService().LoadAsync(projectPath);
        var original = project.TimelineClips.First(c => c.HasVideo);
        var directory = Path.GetFullPath("test-results/ai-performance");
        Directory.CreateDirectory(directory);
        var source = Path.Combine(directory, "source.mkv");
        await Run("ffmpeg", "-v", "error", "-y", "-ss", original.SourceIn.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            "-i", original.SourcePath, "-t", "12", "-an", "-c:v", "copy", source);
        var media = await new FfprobeService().ProbeAsync(source);
        var settings = JsonSerializer.Deserialize<ExportSettings>(JsonSerializer.Serialize(project.ExportSettings))!;
        settings.AiUpscale = settings.AiUpscale with { Model = AiUpscaleModel.RealEsrganGeneral, Backend = AiUpscaleBackend.OpenVino };
        settings.Denoise = original.Denoise; settings.Brightness = original.Brightness;
        settings.Contrast = original.Contrast; settings.Saturation = original.Saturation;
        var processor = new ExportService();
        var pixels = new List<byte[]>();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        foreach (var backend in new[] { AiUpscaleBackend.Vulkan, AiUpscaleBackend.OpenVino })
        {
            var quality = JsonSerializer.Deserialize<ExportSettings>(JsonSerializer.Serialize(settings))!;
            quality.AiUpscale = quality.AiUpscale with { Backend = backend, Strength = 1 };
            var path = Path.Combine(directory, backend + ".png");
            Console.WriteLine($"QUALITY: {backend}, full AI strength, real VHS frame with project RF/QTGMC/sharpen/color settings.");
            await processor.RenderStillAsync(media, .4, quality, path, cancellation.Token);
            pixels.Add(await Run("ffmpeg", "-v", "error", "-i", path, "-frames:v", "1", "-pix_fmt", "rgb24", "-f", "rawvideo", "pipe:1"));
        }
        if (pixels[0].Length != pixels[1].Length) throw new Exception("Backend output dimensions differ.");
        long difference = 0;
        var histogram = new long[256];
        for (var i = 0; i < pixels[0].Length; i++) { var delta = Math.Abs(pixels[0][i] - pixels[1][i]); difference += delta; histogram[delta]++; }
        var mean = difference / (double)pixels[0].Length;
        long count = 0; var percentile99 = 255;
        for (var i = 0; i < histogram.Length; i++) { count += histogram[i]; if (count >= pixels[0].Length * .99) { percentile99 = i; break; } }
        Console.WriteLine($"QUALITY: OpenVINO FP16 vs NCNN FP32: RGB mean error {mean:0.000}/255, 99th percentile {percentile99}/255.");
        if (mean > 1.5 || percentile99 > 5) throw new Exception("GPU backend changed the picture too much or introduced stripe corruption.");

        var clips = new List<ProjectClip>
        {
            new(media) { HasAudio = false, SourceOut = 10, Denoise = original.Denoise,
                Brightness = original.Brightness, Contrast = original.Contrast, Saturation = original.Saturation }
        };
        if (project.TimelineClips.FirstOrDefault(c => c.HasAudio) is { } audio)
        {
            var audioMedia = await new FfprobeService().ProbeAsync(audio.SourcePath);
            clips.Add(new(audioMedia) { HasVideo = false, SourceIn = audio.SourceIn, SourceOut = audio.SourceIn + 10,
                AudioLinked = audio.AudioLinked, AudioIn = audio.AudioIn, AudioOut = audio.AudioOut,
                AudioGainDb = audio.AudioGainDb, AudioShiftMilliseconds = audio.AudioShiftMilliseconds, AudioDenoise = audio.AudioDenoise });
        }
        var outputPath = Path.Combine(directory, "openvino-10s.mkv");
        var timer = Stopwatch.StartNew();
        double? renderStarted = null, renderEnded = null;
        var lastStatus = string.Empty; var lastPrint = -1d;
        Console.WriteLine("FULL EXPORT: 10s with the project's real filters, AI blend, watermark, audio and hardware AV1 encoder.");
        await processor.ExportSequenceAsync(clips, outputPath, settings, project.Watermark,
            new ExportProgressMonitor.Forward(p =>
            {
                var elapsed = timer.Elapsed.TotalSeconds;
                if (p.Status.Contains("AI upscale + render")) renderStarted ??= elapsed;
                else if (renderStarted.HasValue) renderEnded ??= elapsed;
                if (lastStatus != p.Status || elapsed - lastPrint >= 1)
                {
                    Console.WriteLine($"{elapsed:0.0}s · {p.Percent:0.0}% · {p.Status} · {p.Detail}");
                    lastStatus = p.Status; lastPrint = elapsed;
                }
            }), cancellation.Token, rangeStart: 0, rangeDuration: 10);
        timer.Stop();
        var rendered = await new FfprobeService().ProbeAsync(outputPath);
        var countedFrames = System.Text.Encoding.UTF8.GetString(await Run("ffprobe", "-v", "error", "-select_streams", "v:0", "-count_frames",
            "-show_entries", "stream=nb_read_frames", "-of", "default=nw=1:nk=1", outputPath));
        var frames = long.Parse(countedFrames.Trim(), System.Globalization.CultureInfo.InvariantCulture);
        if (frames != (long)Math.Round(10 * media.FramesPerSecond * settings.FrameRateMultiplier))
            throw new Exception("AI export dropped or duplicated output frames.");
        var renderSeconds = (renderEnded ?? timer.Elapsed.TotalSeconds) - (renderStarted ?? 0);
        var report = new
        {
            project = projectPath, sourceSize = $"{media.Width}x{media.Height}", outputSize = $"{rendered.Width}x{rendered.Height}",
            backend = "Intel OpenVINO GPU FP16", model = "Real-ESRGAN General (same ONNX weights)",
            strength = settings.AiUpscale.Strength, qtgmcGpu = settings.EnableQtgmcGpu, denoise = original.Denoise.ToString(),
            duration = rendered.DurationSeconds, outputFps = rendered.FramesPerSecond, frames,
            totalSeconds = timer.Elapsed.TotalSeconds, totalFps = frames / timer.Elapsed.TotalSeconds,
            renderSeconds, renderFps = frames / renderSeconds, meanError = mean, percentile99,
            output = outputPath
        };
        await File.WriteAllTextAsync(Path.Combine(directory, "results.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine(JsonSerializer.Serialize(report));
        if (Math.Abs(rendered.DurationSeconds - 10) > .1 || rendered.Width != settings.OutputWidth || rendered.Height != settings.OutputHeight ||
            Math.Abs(rendered.FramesPerSecond - media.FramesPerSecond * settings.FrameRateMultiplier) > .01)
            throw new Exception("Full export changed duration, size or frame rate.");
        if (report.renderFps < 5) throw new Exception("AI render remains too slow on the tested Arc GPU.");
    }
}
