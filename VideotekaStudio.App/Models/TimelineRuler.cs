using System.Globalization;

namespace VideotekaStudio.App.Models;

public readonly record struct TimelineTick(double Seconds, bool IsMajor, string Label);
public sealed record TimelineRulerLayout(double MajorInterval, IReadOnlyList<TimelineTick> Ticks);

public static class TimelineRuler
{
    private static readonly double[] Intervals =
    [
        0.0001, 0.0002, 0.0005, 0.001, 0.002, 0.005, 0.01, 0.02, 0.05,
        0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900,
        1800, 3600, 7200, 10800, 21600, 43200, 86400
    ];

    public static TimelineRulerLayout Create(double start, double duration, double width)
    {
        duration = Math.Max(0.04, duration);
        width = Math.Max(1, width);
        var desiredInterval = duration * 100 / width;
        var major = Intervals.FirstOrDefault(interval => interval >= desiredInterval);
        if (major == 0) major = Math.Ceiling(desiredInterval / 86400) * 86400;
        var minor = Intervals.Where(interval => interval < major && interval * width / duration >= 12 &&
                Math.Abs(major / interval - Math.Round(major / interval)) < 1e-6)
            .OrderBy(interval => Math.Abs(Math.Log(interval / (major / 5))))
            .FirstOrDefault(major);
        var majorEvery = (long)Math.Round(major / minor);
        var first = (long)Math.Ceiling(Math.Max(0, start) / minor - 1e-8);
        var last = (long)Math.Floor((start + duration) / minor + 1e-8);
        var ticks = new List<TimelineTick>();
        for (var index = first; index <= last; index++)
        {
            var seconds = index * minor;
            var isMajor = index % majorEvery == 0;
            ticks.Add(new TimelineTick(seconds, isMajor, isMajor ? FormatTime(seconds, major) : string.Empty));
        }
        return new TimelineRulerLayout(major, ticks);
    }

    public static string FormatTime(double seconds, double interval)
    {
        var milliseconds = (long)Math.Round(Math.Max(0, seconds) * 1000);
        var time = TimeSpan.FromMilliseconds(milliseconds);
        var label = $"{(long)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}";
        return interval < 1 ? label + "." + time.Milliseconds.ToString("000", CultureInfo.InvariantCulture) : label;
    }
}
