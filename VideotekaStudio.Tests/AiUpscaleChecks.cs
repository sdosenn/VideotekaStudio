using System.Diagnostics;
using System.Text.Json;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

internal static class AiUpscaleChecks
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static async Task<byte[]> Run(string tool, params string[] arguments)
    {
        var info = new ProcessStartInfo(tool) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in arguments) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var errors = process.StandardError.ReadToEndAsync();
        using var data = new MemoryStream();
        await process.StandardOutput.BaseStream.CopyToAsync(data);
        await process.WaitForExitAsync();
        Check(process.ExitCode == 0, await errors);
        return data.ToArray();
    }

    public static async Task RunAsync(bool gpu)
    {
        var ai = new AiUpscaleSettings { Model = AiUpscaleModel.RealEsrganGeneral, Strength = .4, DeviceIndex = 0 };
        var project = new ProjectDocument { ExportSettings = new() { AiUpscale = ai } };
        Check(JsonSerializer.Deserialize<ProjectDocument>(JsonSerializer.Serialize(project))!.ExportSettings.AiUpscale == ai &&
              !JsonSerializer.Deserialize<ExportSettings>("{}")!.AiUpscale.Enabled,
            "AI settings must survive project/history snapshots and default to Off for legacy projects.");
        var explicitBackend = ai with { Backend = AiUpscaleBackend.OpenVino };
        Check(JsonSerializer.Deserialize<AiUpscaleSettings>(JsonSerializer.Serialize(explicitBackend)) == explicitBackend &&
            JsonSerializer.Deserialize<AiUpscaleSettings>("{\"Model\":1}")!.Backend == AiUpscaleBackend.Auto,
            "Explicit backend must persist and old enabled AI settings must automatically adopt the fast Intel path.");
        var zero = new ExportSettings { AiUpscale = ai with { Strength = 0 } };
        var bypass = AiUpscaleService.ResizeScript(zero, false);
        Check(!bypass.Contains("ncnn") && !bypass.Contains("core.ov"), "Zero strength must use the standard resize without loading GPU/model files.");
        Check(AiUpscaleService.ResolveBackend(ai, intelGpu: true) == AiUpscaleBackend.OpenVino &&
            AiUpscaleService.ResolveBackend(ai, intelGpu: false) == AiUpscaleBackend.Vulkan &&
            AiUpscaleService.ResolveBackend(ai with { Backend = AiUpscaleBackend.Vulkan }, intelGpu: true) == AiUpscaleBackend.Vulkan &&
            AiUpscaleService.ResolveBackend(ai with { Backend = AiUpscaleBackend.OpenVino }, intelGpu: false) == AiUpscaleBackend.OpenVino,
            "Auto must select Intel OpenVINO on Intel GPUs and preserve explicit backend selection.");
        var ov = AiUpscaleService.ResizeScript(new() { AiUpscale = ai with { Backend = AiUpscaleBackend.OpenVino } }, false);
        Check(ov.Contains("core.ov.Model") && ov.Contains("device=\"GPU.0\"") && ov.Contains("INFERENCE_PRECISION_HINT=\"f16\"") &&
            !ov.Contains("core.ncnn") && !ov.Contains("device=\"CPU\""),
            "OpenVINO must target GPU explicitly, use GPU FP16, and never silently fall back to CPU/slow Vulkan.");
        var media = new MediaInfo("source", "source", 128, 96, 25, 20, "ffv1", "tb", "PCM");
        var video = new ProjectClip(media) { HasAudio = false, TimelineStart = 0, SourceIn = 1, SourceOut = 16 };
        var audio = new ProjectClip(media) { HasVideo = false, TimelineStart = 2, SourceIn = 5, SourceOut = 18, AudioLinked = false, AudioIn = 1, AudioOut = 20, AudioShiftMilliseconds = 100 };
        var parts = TimelineComposition.SelectRange([video, audio], 3, 10);
        Check(parts.Count == 1 && parts[0].Start == 3 && parts[0].End == 13 && ReferenceEquals(parts[0].Audio, audio) &&
              video.SourceIn == 1 && audio.AudioIn == 1 && audio.AudioShiftMilliseconds == 100,
            "Test exports must intersect the original timeline while retaining independent audio mapping and leaving the edit untouched.");
        Check(TimelineComposition.SelectRange([video], 30, 10).Count == 0 &&
              TimelineComposition.SelectRange([video], 14, 10).Single().Duration == 1,
            "Test export must stop at timeline end and identify an empty range.");
        var description = ExportSettingsDescription.Build(project.ExportSettings, [video], null);
        Check(description.Contains("Real-ESRGAN General") && description.Contains("strength 40%"), "Clipboard summary must include active AI model and blend strength.");
        Console.WriteLine("PASS: AI settings persistence/defaults, zero-strength bypass, concise description and non-mutating timeline test ranges.");
        if (!gpu) return;
        var directory = Path.Combine(Path.GetTempPath(), "stax-ai-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var source = Path.Combine(directory, "source.mkv");
            // Leave RGB headroom so clipping at PNG conversion doesn't distort
            // the expected midpoint of the blend.
            await Run("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "testsrc2=s=128x96:r=25:d=1,noise=alls=8:allf=t+u:all_seed=721,hue=s=0.5,lutyuv=y='val*0.6+40',format=yuv422p10le,setfield=tff", "-c:v", "ffv1", source);
            var sourceMedia = await new FfprobeService().ProbeAsync(source);
            var settings = new ExportSettings { OutputWidth = 256, OutputHeight = 192, EnableFineSharp = false,
                EnableDeinterlace = true, QtgmcPreset = "Fast", SourceMatch = 0,
                EnableQtgmcGpu = File.Exists(ExportToolPaths.QtgmcGpuPlugin) };
            var paths = new List<string>();
            var pixels = new List<byte[]>();
            foreach (var strength in new[] { 0d, 1d, .5 })
            {
                settings.AiUpscale = ai with { Strength = strength };
                var path = Path.Combine(directory, $"strength-{strength}.png");
                await new ExportService().RenderStillAsync(sourceMedia, .12, settings, path, CancellationToken.None);
                paths.Add(path);
                pixels.Add(await Run("ffmpeg", "-v", "error", "-i", path, "-pix_fmt", "rgb24", "-frames:v", "1", "-f", "rawvideo", "pipe:1"));
            }
            Check(pixels.All(image => image.Length == 256 * 192 * 3), "AI stills must match the requested output dimensions.");
            var change = pixels[0].Zip(pixels[1]).Average(pair => Math.Abs(pair.First - pair.Second));
            var blendError = Enumerable.Range(0, pixels[0].Length).Average(i => Math.Abs(pixels[2][i] - (pixels[0][i] + pixels[1][i]) / 2d));
            Console.WriteLine($"GPU AI still: model vs spline mean pixel change {change:0.00}; 50% blend midpoint error {blendError:0.00} / 255.");
            Check(change > .5 && change < 20 && blendError < 1,
                "Actual model inference must change pixels without corrupting the image; 50% strength must preserve the blend midpoint (guards against Arc FP16 stripe corruption).");
            Console.WriteLine($"PASS: actual {AiUpscaleService.BackendName(settings.AiUpscale)} Real-ESRGAN inference, QTGMC → AI → target size, zero/full/half strength and PNG output.");
            if (settings.EnableQtgmcGpu) Console.WriteLine("PASS: combined Vulkan NNEDI3 QTGMC interpolation + GPU AI upscale in the same renderer.");
        }
        finally { Directory.Delete(directory, true); }
        await TimelineOverlapChecks.RunAsync(aiUpscale: true, testRange: true);
    }
}
