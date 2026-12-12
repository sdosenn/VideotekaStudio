using System.Diagnostics;
using System.Text.Json;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

internal static class ExportOptimizationChecks
{
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    public static async Task RunAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), "stax-export-optimization-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var preferences = new ExportPreferencesService(Path.Combine(directory, "export.json"));
            var settings = new ExportSettings { EnableQtgmcGpu = true, QtgmcGpuDeviceIndex = 1, FineSharpBeforeUpscale = true,
                OutputWidth = 1920, OutputHeight = 1440, QtgmcPreset = "Slow", SourceMatch = 2,
                VideoCodec = "av1", CqpQuality = 60, EnableWatermark = false, EnableDeinterlace = true,
                AiUpscale = new() { Model = AiUpscaleModel.RealEsrganGeneral, Strength = .4 },
                CropLeft = .1, CropWidth = .8, AudioGainDb = 12, Brightness = .1, Denoise = Hqdn3dPreset.RfStrong };
            preferences.Save(settings);
            var loaded = preferences.Load();
            Check(loaded is { EnableQtgmcGpu: true, QtgmcGpuDeviceIndex: 1, FineSharpBeforeUpscale: true,
                OutputWidth: 1920, OutputHeight: 1440, QtgmcPreset: "Slow", SourceMatch: 2, VideoCodec: "av1", CqpQuality: 60,
                EnableWatermark: false, EnableDeinterlace: true } && loaded.AiUpscale == settings.AiUpscale,
                "New-project defaults must retain all export controls, including GPU/model/strength and sharpening order.");
            Check(loaded.CropLeft == 0 && loaded.CropWidth == 1 && loaded.AudioGainDb == 0 && loaded.Brightness == 0 &&
                loaded.Denoise == Hqdn3dPreset.Off && settings.CropLeft == .1 && settings.AudioGainDb == 12,
                "New-project defaults must not mutate the existing project or inherit another clip's crop/gain/effects.");
            var projectPath = Path.Combine(directory, "project.srop");
            await new ProjectFileService().SaveAsync(projectPath, new() { ExportSettings = settings });
            Check((await new ProjectFileService().LoadAsync(projectPath)).ExportSettings is
                { EnableQtgmcGpu: true, FineSharpBeforeUpscale: true, CropLeft: .1, AudioGainDb: 12 },
                "Project export settings and framing must remain independent of sanitized new-project defaults.");
            await File.WriteAllTextAsync(Path.Combine(directory, "export.json"), "broken");
            Check(!preferences.Load().EnableQtgmcGpu, "Invalid preference files must recover to safe defaults.");

            var media = new MediaInfo("source", "source", 720, 576, 25, 30, "ffv1", "tb", "PCM");
            var video = new ProjectClip(media) { HasAudio = false, SourceOut = 10 };
            var audio = new ProjectClip(media) { HasVideo = false, SourceOut = 9.97847 };
            var segments = TimelineComposition.Build([video, audio]);
            var runs = TimelineComposition.VideoRuns(segments);
            Check(segments.Count == 2 && runs.Count == 1 && runs[0].Start == 0 && runs[0].End == 10 &&
                ReferenceEquals(runs[0].Video, video) && audio.SourceOut == 9.97847,
                "A subframe A1 endpoint must not create another video render or change audio edit timing.");
            var next = new ProjectClip(media) { HasAudio = false, TimelineStart = 11, SourceOut = 2 };
            var withGap = TimelineComposition.VideoRuns(TimelineComposition.Build([video, next]));
            Check(withGap.Count == 3 && withGap[1].Video is null && withGap[1].Duration == 1 && withGap[2].Video == next,
                "Video runs must preserve real clip changes and black gaps.");

            var source = Path.Combine(directory, "source.mkv");
            var info = new ProcessStartInfo("ffmpeg") { RedirectStandardError = true };
            foreach (var arg in new[] { "-v", "error", "-f", "lavfi", "-i", "color=blue:s=64x48:r=25:d=0.4", "-c:v", "ffv1", source }) info.ArgumentList.Add(arg);
            using (var process = Process.Start(info)!)
            {
                var errors = process.StandardError.ReadToEndAsync();
                await process.WaitForExitAsync();
                Check(process.ExitCode == 0, await errors);
            }
            var cache = new VideoSourceCache(Path.Combine(directory, "cache"));
            var sourceMedia = await new FfprobeService().ProbeAsync(source);
            var first = await cache.TimesAsync(sourceMedia, null, CancellationToken.None);
            var updates = new List<ExportProgress>();
            var second = await cache.TimesAsync(sourceMedia, new ExportProgressMonitor.Forward(updates.Add), CancellationToken.None);
            Check(first.Length == 10 && first.SequenceEqual(second) && updates.Any(p => p.Detail.Contains("cached")),
                "The second timestamp request must reuse the complete original index without rescanning source packets.");
            var identity = cache.PathFor(source, ".json");
            var working = Path.Combine(directory, "working.bsindex");
            await File.WriteAllTextAsync(working, "completed native index");
            cache.StoreBestSource(source, working);
            File.Delete(working);
            cache.RestoreBestSource(source, working);
            Check(File.ReadAllText(working) == "completed native index", "BestSource must restore a private working copy of the completed index.");
            File.SetLastWriteTimeUtc(source, File.GetLastWriteTimeUtc(source).AddSeconds(2));
            Check(cache.PathFor(source, ".json") != identity, "Replacing source media must invalidate cached timestamps/native indexes.");
            var rescanned = new List<ExportProgress>();
            await cache.TimesAsync(sourceMedia, new ExportProgressMonitor.Forward(rescanned.Add), CancellationToken.None);
            Check(!rescanned.Any(p => p.Detail.Contains("cached")), "Changed source media must actually be rescanned.");
            using var cancel = new CancellationTokenSource(); cancel.Cancel();
            try { await cache.TimesAsync(sourceMedia, null, cancel.Token); throw new Exception("Canceled scan unexpectedly completed."); }
            catch (OperationCanceledException) { }
            Console.WriteLine("PASS: persistent export defaults vs project/clip settings, GPU/sharpen order, independent video runs, subframe A1 ends, timestamp/native index reuse, source invalidation and cancellation.");
        }
        finally { Directory.Delete(directory, true); }
    }
}
