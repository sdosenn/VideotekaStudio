namespace VideotekaStudio.App.Models;

public static class TimelineSnapping
{
    public static double SnapPosition(double value, IReadOnlyList<ProjectClip> clips, double tolerance,
        double maximum, bool enabled)
    {
        value = Math.Clamp(value, 0, maximum);
        if (!enabled) return value;
        var closest = value;
        var distance = double.PositiveInfinity;
        foreach (var clip in clips)
        {
            if (!clip.HasVideo && !clip.HasAudio) continue;
            foreach (var edge in new[] { clip.TimelineStart, clip.TimelineStart + clip.Duration })
            {
                if (edge < 0 || edge > maximum) continue;
                var delta = Math.Abs(value - edge);
                if (delta <= tolerance && (delta < distance || delta == distance && edge < closest))
                { closest = edge; distance = delta; }
            }
        }
        return closest;
    }

    public static double SnapEdge(double value, double playhead, double tolerance,
        double minimum, double maximum, bool enabled)
    {
        value = Math.Clamp(value, minimum, maximum);
        return enabled && playhead >= minimum && playhead <= maximum && Math.Abs(value - playhead) <= tolerance
            ? playhead : value;
    }

    public static double SnapMove(double start, double duration, double playhead, double tolerance,
        double minimum, double maximum, bool enabled)
    {
        start = Math.Clamp(start, minimum, maximum);
        if (!enabled) return start;
        var candidates = new[] { playhead, playhead - duration }
            .Where(candidate => candidate >= minimum && candidate <= maximum && Math.Abs(candidate - start) <= tolerance)
            .OrderBy(candidate => Math.Abs(candidate - start));
        return candidates.FirstOrDefault(start);
    }
}
