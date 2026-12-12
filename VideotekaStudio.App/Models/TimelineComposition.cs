namespace VideotekaStudio.App.Models;

public sealed record TimelineSegment(double Start, double End, ProjectClip? Video, ProjectClip? Audio, ProjectClip? Audio2 = null)
{
    public double Duration => End - Start;
}

public static class TimelineComposition
{
    public const int AudioTrackCount = 2;

    public static bool SharesTrack(ProjectClip left, ProjectClip right) =>
        left.HasVideo && right.HasVideo || left.HasAudio && right.HasAudio && left.AudioTrack == right.AudioTrack;

    public static (double PreviousEnd, double NextStart) NeighborBounds(IReadOnlyList<ProjectClip> clips, ProjectClip clip)
    {
        var neighbors = clips.Where(other => !ReferenceEquals(other, clip) && SharesTrack(clip, other)).ToArray();
        return (neighbors.Where(other => other.TimelineStart <= clip.TimelineStart)
                .Select(other => other.TimelineStart + other.Duration).DefaultIfEmpty(0).Max(),
            neighbors.Where(other => other.TimelineStart > clip.TimelineStart)
                .Select(other => other.TimelineStart).DefaultIfEmpty(double.PositiveInfinity).Min());
    }

    // A dragged clip may jump over its neighbours into any gap it fits, so clips can be reordered.
    // Returns the start nearest to the wanted one and the range it can slide in within that gap.
    public static (double Start, double Minimum, double Maximum) NearestFreeSlot(IReadOnlyList<ProjectClip> clips,
        ProjectClip clip, double wanted)
    {
        var best = (Start: double.NaN, Minimum: 0d, Maximum: 0d);
        foreach (var (start, end) in FreeGaps(clips, clip))
        {
            var latest = end - clip.Duration;
            if (latest < start - 1e-9) continue;
            var candidate = Math.Clamp(wanted, start, Math.Max(start, latest));
            if (double.IsNaN(best.Start) || Math.Abs(candidate - wanted) < Math.Abs(best.Start - wanted))
                best = (candidate, start, Math.Max(start, latest));
        }
        return best;
    }

    public static bool Fits(IReadOnlyList<ProjectClip> clips, ProjectClip clip, double start) =>
        start >= 0 && !clips.Any(other => !ReferenceEquals(other, clip) && SharesTrack(clip, other) &&
            start < other.TimelineStart + other.Duration - 1e-9 && start + clip.Duration > other.TimelineStart + 1e-9);

    // Empty stretches on every track the clip uses; the last one is open-ended.
    private static List<(double Start, double End)> FreeGaps(IReadOnlyList<ProjectClip> clips, ProjectClip clip)
    {
        var gaps = new List<(double Start, double End)>();
        var cursor = 0d;
        foreach (var other in clips.Where(other => !ReferenceEquals(other, clip) && SharesTrack(clip, other))
                     .OrderBy(other => other.TimelineStart))
        {
            if (other.TimelineStart > cursor) gaps.Add((cursor, other.TimelineStart));
            cursor = Math.Max(cursor, other.TimelineStart + other.Duration);
        }
        gaps.Add((cursor, double.PositiveInfinity));
        return gaps;
    }

    // Audio At(..., video: false) means A1.
    public static ProjectClip? At(IReadOnlyList<ProjectClip> clips, double position, bool video) =>
        video ? clips.FirstOrDefault(clip => clip.HasVideo && Covers(clip, position)) : AudioAt(clips, position, 1);

    public static ProjectClip? AudioAt(IReadOnlyList<ProjectClip> clips, double position, int track) =>
        clips.FirstOrDefault(clip => clip.HasAudio && clip.AudioTrack == track && Covers(clip, position));

    public static bool IsAudioRangeFree(IReadOnlyList<ProjectClip> clips, int track, double start, double end, ProjectClip? except = null) =>
        !clips.Any(other => !ReferenceEquals(other, except) && other.HasAudio && other.AudioTrack == track &&
            start < other.TimelineStart + other.Duration - 1e-9 && end > other.TimelineStart + 1e-9);

    private static bool Covers(ProjectClip clip, double position) =>
        position >= clip.TimelineStart && position < clip.TimelineStart + clip.Duration;

    public static IReadOnlyList<TimelineSegment> SelectRange(IReadOnlyList<ProjectClip> clips, double start, double duration)
    {
        if (!double.IsFinite(start) || !double.IsFinite(duration) || start < 0 || duration <= 0)
            throw new ArgumentOutOfRangeException(nameof(start), "Invalid timeline test range.");
        var end = start + duration;
        return Build(clips).Where(segment => segment.End > start && segment.Start < end)
            .Select(segment => segment with { Start = Math.Max(start, segment.Start), End = Math.Min(end, segment.End) })
            .ToArray();
    }

    public static IReadOnlyList<TimelineSegment> Build(IReadOnlyList<ProjectClip> clips)
    {
        var boundaries = clips.SelectMany(clip => new[] { clip.TimelineStart, clip.TimelineStart + clip.Duration })
            .Append(0).Distinct().Order().ToArray();
        var result = new List<TimelineSegment>();
        for (var i = 0; i + 1 < boundaries.Length; i++)
        {
            var start = boundaries[i];
            result.Add(new TimelineSegment(start, boundaries[i + 1], At(clips, start, true),
                AudioAt(clips, start, 1), AudioAt(clips, start, 2)));
        }
        return result;
    }

    // Drops the audio of muted tracks; muted is indexed by track number - 1.
    public static IReadOnlyList<TimelineSegment> WithoutMutedAudio(IReadOnlyList<TimelineSegment> segments, IReadOnlyList<bool>? muted) =>
        muted is null || !muted.Any(value => value) ? segments : segments.Select(segment => segment with
        {
            Audio = muted.ElementAtOrDefault(0) ? null : segment.Audio,
            Audio2 = muted.ElementAtOrDefault(1) ? null : segment.Audio2
        }).ToArray();

    // Cuts runs longer than maxSeconds(run) into chunks of a whole number of frames, so consecutive chunks
    // pick up exactly where the previous one stopped.
    public static IReadOnlyList<TimelineSegment> SplitLongRuns(IReadOnlyList<TimelineSegment> runs,
        Func<TimelineSegment, double?> maxSeconds, Func<TimelineSegment, double> fps)
    {
        var result = new List<TimelineSegment>();
        foreach (var run in runs)
        {
            var rate = fps(run);
            if (maxSeconds(run) is not { } limit || !(rate > 0) || run.Duration <= limit + 1 / rate)
            {
                result.Add(run);
                continue;
            }
            var chunk = Math.Max(1, Math.Floor(limit * rate)) / rate;
            var count = (int)Math.Ceiling(run.Duration / chunk - 1e-6);
            for (var index = 0; index < count; index++)
                result.Add(run with
                {
                    Start = run.Start + index * chunk,
                    End = index == count - 1 ? run.End : run.Start + (index + 1) * chunk
                });
        }
        return result;
    }

    public static IReadOnlyList<TimelineSegment> VideoRuns(IReadOnlyList<TimelineSegment> segments)
    {
        var runs = new List<TimelineSegment>();
        foreach (var segment in segments)
        {
            if (runs.Count > 0 && ReferenceEquals(runs[^1].Video, segment.Video) &&
                Math.Abs(runs[^1].End - segment.Start) < 1e-9)
                runs[^1] = runs[^1] with { End = segment.End };
            else runs.Add(segment with { Audio = null, Audio2 = null });
        }
        return runs;
    }
}
