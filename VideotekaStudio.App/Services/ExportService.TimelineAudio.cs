using System.Diagnostics;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

public sealed partial class ExportService
{
    // Renders each audio track that has content as gapless lossless audio, then mixes them at unity gain.
    private static async Task<string> PrepareTimelineAudioAsync(IReadOnlyList<TimelineSegment> segments,
        string directory, ExportSettings settings, IProgress<ExportProgress> progress, CancellationToken token)
    {
        var tracks = new[] { (Track: 1, Select: (Func<TimelineSegment, ProjectClip?>)(part => part.Audio)),
                (Track: 2, Select: part => part.Audio2) }
            .Where(track => segments.Any(part => track.Select(part) is not null)).ToArray();
        if (tracks.Length == 0) tracks = [(1, part => part.Audio)];
        var lists = new List<string>();
        for (var t = 0; t < tracks.Length; t++)
        {
            var stage = ExportProgressMonitor.Range(progress, t * 90d / tracks.Length, (t + 1) * 90d / tracks.Length);
            lists.Add(await PrepareTrackAudioAsync(segments, tracks[t].Select, tracks[t].Track, directory, settings, stage, token));
        }
        var output = Path.Combine(directory, "timeline-audio.mka");
        var info = NewProcess(ExportToolPaths.Ffmpeg);
        AddArguments(info, "-hide_banner", "-loglevel", "error", "-y");
        foreach (var list in lists) AddArguments(info, "-f", "concat", "-safe", "0", "-i", list);
        if (lists.Count > 1)
            AddArguments(info, "-filter_complex",
                $"{string.Concat(lists.Select((_, i) => $"[{i}:a:0]"))}amix=inputs={lists.Count}:duration=longest:normalize=0[mix]",
                "-map", "[mix]");
        else AddArguments(info, "-map", "0:a:0");
        AddArguments(info, "-c:a", "aac", "-b:a", "192k", output);
        ExportProgressMonitor.EnableFfmpeg(info);
        var encoding = new ExportProgressMonitor.Stage(segments.Sum(p => p.Duration),
            lists.Count > 1 ? "Mixing A1 + A2" : "Encoding timeline audio",
            ExportProgressMonitor.Range(progress, 90, 100), "s");
        encoding.Start();
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not encode timeline audio.");
        using var cancel = token.Register(() => TryKill(process));
        var errors = process.StandardError.ReadToEndAsync(token);
        await Task.WhenAll(process.WaitForExitAsync(token),
            ExportProgressMonitor.ReadFfmpegAsync(process.StandardOutput, encoding, token, frames: false));
        if (process.ExitCode != 0) throw new InvalidOperationException($"Timeline audio failed: {await errors}");
        return output;
    }

    private static async Task<string> PrepareTrackAudioAsync(IReadOnlyList<TimelineSegment> segments,
        Func<TimelineSegment, ProjectClip?> select, int track, string directory, ExportSettings settings,
        IProgress<ExportProgress> progress, CancellationToken token)
    {
        var runs = new List<TimelineSegment>();
        foreach (var part in segments)
        {
            if (runs.Count > 0 && ReferenceEquals(select(runs[^1]), select(part)))
                runs[^1] = runs[^1] with { End = part.End };
            else runs.Add(part);
        }
        var paths = new List<string>();
        for (var i = 0; i < runs.Count; i++)
        {
            var part = runs[i];
            var path = Path.Combine(directory, $"audio{track}-{i:000}.wav");
            paths.Add(path);
            var stage = ExportProgressMonitor.Range(progress, i * 100d / runs.Count, (i + 1) * 100d / runs.Count);
            var audio = select(part);
            if (audio is null || audio.Media.AudioDescription.StartsWith("No audio", StringComparison.OrdinalIgnoreCase))
                await CreateSilentAudioAsync(part.Duration, path, token, stage, lossless: true);
            else
            {
                var clipSettings = CloneSettings(settings, audio);
                var sourcePosition = audio.SourceIn + part.Start - audio.TimelineStart;
                var rangeStart = Math.Clamp(AudioTiming.SourcePosition(sourcePosition, audio.SourceIn,
                    audio.AudioIn, audio.AudioLinked, audio.AudioShiftMilliseconds),
                    AudioTiming.SourceStart(audio.AudioLinked, audio.AudioIn),
                    AudioTiming.SourceEnd(audio.AudioLinked, audio.AudioOut, audio.Media.DurationSeconds));
                var processed = await AudioDenoiseService.GetProcessedRangeAsync(audio.Media.Path, audio.Media.DurationSeconds,
                    rangeStart, part.Duration, audio.AudioDenoise, token, ExportProgressMonitor.Range(stage, 0, 50));
                await ExtractAudioAsync(processed.Path, sourcePosition, audio.AudioIn, audio.AudioOut,
                    audio.Media.DurationSeconds, audio.AudioLinked, part.Duration, path, clipSettings, token,
                    audio.SourceIn, ExportProgressMonitor.Range(stage, 50, 100), processed.SourceOffset, lossless: true);
            }
        }
        var list = Path.Combine(directory, $"audio{track}-concat.txt");
        await File.WriteAllLinesAsync(list, paths.Select(path => $"file '{path.Replace("'", "'\\''")}'"), token);
        return list;
    }
}
