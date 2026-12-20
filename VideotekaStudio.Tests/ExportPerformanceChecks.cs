using System.Diagnostics;
using System.Text.Json;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

internal static class ExportPerformanceChecks
{
    private static async Task<string> Run(string tool, params string[] args)
    {
        var info = new ProcessStartInfo(tool) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var errors = await stderr;
        if (process.ExitCode != 0) throw new Exception(errors);
        return await stdout + errors;
    }

    public static async Task RunAsync(string projectPath)
    {
        var project = await new ProjectFileService().LoadAsync(projectPath);
        var original = project.TimelineClips.First(c => c.HasVideo);
        var directory = Path.GetFullPath("test-results/export-performance");
        Directory.CreateDirectory(directory);
        var source = Path.Combine(directory, "source.mkv");
        await Run(VideotekaStudio.App.Models.ExportToolPaths.Ffmpeg, "-v", "error", "-y", "-ss", original.SourceIn.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            "-i", original.SourcePath, "-t", "6", "-an", "-c:v", "copy", source);
        var media = await new FfprobeService().ProbeAsync(source);
        var results = new List<object>();
        foreach (var (name, gpu, sourceSharp) in new[]
            { ("cpu-output-sharp", false, false), ("gpu-output-sharp", true, false), ("gpu-source-sharp", true, true), ("cpu-source-sharp", false, true) })
        {
            var settings = JsonSerializer.Deserialize<ExportSettings>(JsonSerializer.Serialize(project.ExportSettings))!;
            settings.EnableQtgmcGpu = gpu;
            settings.FineSharpBeforeUpscale = sourceSharp;
            settings.Denoise = original.Denoise;
            settings.Brightness = original.Brightness; settings.Contrast = original.Contrast; settings.Saturation = original.Saturation;
            settings.EnableWatermark = false;
            var output = Path.Combine(directory, name + ".mkv");
            var timer = Stopwatch.StartNew();
            Console.WriteLine($"BENCH START: {name}, QTGMC {settings.QtgmcPreset}, SourceMatch {settings.SourceMatch}, {settings.OutputWidth}x{settings.OutputHeight}");
            var lastStage = string.Empty;
            var stageStarted = 0d;
            var stages = new Dictionary<string, double>();
            using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(4));
            await new ExportService().ExportAsync(media, 0, 4, output, settings,
                new ExportProgressMonitor.Forward(p =>
                {
                    if (p.Status != lastStage)
                    {
                        var now = timer.Elapsed.TotalSeconds;
                        if (lastStage.Length > 0) stages[lastStage] = stages.GetValueOrDefault(lastStage) + now - stageStarted;
                        stageStarted = now;
                        Console.WriteLine($"  {p.Status} · {p.Detail}"); lastStage = p.Status;
                    }
                }), cancel.Token);
            timer.Stop();
            var rendered = await new FfprobeService().ProbeAsync(output);
            if (rendered.Width != settings.OutputWidth || rendered.Height != settings.OutputHeight ||
                Math.Abs(rendered.FramesPerSecond - media.FramesPerSecond * settings.FrameRateMultiplier) > .01 ||
                Math.Abs(rendered.DurationSeconds - 4) > .1) throw new Exception("Benchmark output dimensions/FPS/duration changed.");
            var fps = 4 * media.FramesPerSecond * settings.FrameRateMultiplier / timer.Elapsed.TotalSeconds;
            var entry = new { name, seconds = timer.Elapsed.TotalSeconds, fps, stages, output };
            results.Add(entry);
            await File.WriteAllTextAsync(Path.Combine(directory, "timings.json"), JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"BENCH DONE: {name}: {timer.Elapsed.TotalSeconds:0.00}s, {fps:0.00} output fps including preparation.");
        }
        foreach (var name in new[] { "gpu-output-sharp", "gpu-source-sharp", "cpu-source-sharp" })
        {
            var difference = await Run(VideotekaStudio.App.Models.ExportToolPaths.Ffmpeg, "-hide_banner", "-i", Path.Combine(directory, "cpu-output-sharp.mkv"),
                "-i", Path.Combine(directory, name + ".mkv"), "-filter_complex", "[0:v][1:v]ssim", "-f", "null", "-");
            var summary = string.Join('\n', difference.Split('\n').Where(line => line.Contains("SSIM")));
            Console.WriteLine(name + " " + summary);
            await File.WriteAllTextAsync(Path.Combine(directory, name + "-ssim.txt"), summary);
            await Run(VideotekaStudio.App.Models.ExportToolPaths.Ffmpeg, "-v", "error", "-y", "-ss", "0.4", "-i", Path.Combine(directory, name + ".mkv"), "-frames:v", "1", Path.Combine(directory, name + ".png"));
        }
        await Run(VideotekaStudio.App.Models.ExportToolPaths.Ffmpeg, "-v", "error", "-y", "-ss", "0.4", "-i", Path.Combine(directory, "cpu-output-sharp.mkv"), "-frames:v", "1", Path.Combine(directory, "cpu-output-sharp.png"));
    }
}
