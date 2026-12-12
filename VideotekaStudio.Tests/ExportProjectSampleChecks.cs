using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

internal static class ExportProjectSampleChecks
{
    public static async Task RunAsync(string projectPath, string? videoOverride)
    {
        var project = await new ProjectFileService().LoadAsync(projectPath);
        var clips = new List<ProjectClip>();
        foreach (var state in project.TimelineClips)
        {
            var media = await new FfprobeService().ProbeAsync(state.HasVideo && videoOverride is not null ? videoOverride : state.SourcePath);
            var sourceIn = state.HasVideo && videoOverride is not null ? 0 : state.SourceIn;
            clips.Add(new ProjectClip(media)
            {
                TimelineStart = state.TimelineStart,
                SourceIn = sourceIn, SourceOut = Math.Min(sourceIn + 0.4, media.DurationSeconds),
                AudioIn = state.AudioIn, AudioOut = state.AudioOut,
                HasVideo = state.HasVideo, HasAudio = state.HasAudio, AudioLinked = state.AudioLinked,
                Denoise = state.Denoise, Brightness = state.Brightness, Contrast = state.Contrast, Saturation = state.Saturation,
                AudioShiftMilliseconds = state.AudioShiftMilliseconds, AudioGainDb = state.AudioGainDb,
                AudioDenoise = state.AudioDenoise
            });
        }
        var output = Path.Combine(Path.GetTempPath(), $"videoteka-project-sample-{Guid.NewGuid():N}.mkv");
        using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        await new ExportService().ExportSequenceAsync(clips, output, project.ExportSettings, project.Watermark,
            new Progress<ExportProgress>(), cancel.Token);
        var rendered = await new FfprobeService().ProbeAsync(output);
        var expectedDuration = clips.Max(clip => clip.TimelineStart + clip.Duration);
        if (Math.Abs(rendered.DurationSeconds - expectedDuration) > 0.08)
            throw new Exception($"Sample duration {rendered.DurationSeconds} does not match {expectedDuration}. Raw frame format may be wrong.");
        Console.WriteLine($"PASS: project export sample ({rendered.DurationSeconds:0.000}s, {rendered.FramesPerSecond:0.###} fps): {output}");
    }
}
