namespace VideotekaStudio.App.Models;

public sealed class TimelineViewport
{
    public double Start { get; private set; }
    public double VisibleDuration { get; private set; } = 1;
    public double ScrollDuration { get; private set; } = 60;
    public double ContentDuration { get; private set; } = 1;

    public void SetContentDuration(double duration, bool fit)
    {
        ContentDuration = Math.Max(0.04, duration);
        if (fit)
        {
            VisibleDuration = ContentDuration;
            Start = 0;
            ScrollDuration = Math.Max(60, ContentDuration * 2);
        }
        // Keep the scroll range stable when the last clip gets shorter.
        ScrollDuration = Math.Max(ScrollDuration, ContentDuration + Math.Max(60, VisibleDuration));
        Clamp();
    }

    public void Restore(double start, double visibleDuration)
    {
        VisibleDuration = Math.Max(0.04, visibleDuration);
        ScrollDuration = Math.Max(ScrollDuration, Math.Max(0, start) + VisibleDuration + 60);
        ScrollTo(start);
    }

    public void ZoomAt(double factor, double anchorRatio)
    {
        var anchor = Start + anchorRatio * VisibleDuration;
        VisibleDuration = Math.Clamp(VisibleDuration / factor, 0.1, Math.Max(10, ScrollDuration));
        ScrollTo(anchor - anchorRatio * VisibleDuration);
    }

    public void ScrollTo(double start)
    {
        Start = start;
        Clamp();
    }

    public bool ScrollWhileScrubbing(double pointerX, double left, double width, double elapsedSeconds)
    {
        width = Math.Max(1, width);
        var margin = Math.Min(32, width / 4);
        var velocity = pointerX < left + margin
            ? -Math.Clamp((left + margin - pointerX) / margin, 0, 1)
            : pointerX > left + width - margin
                ? Math.Clamp((pointerX - (left + width - margin)) / margin, 0, 1) : 0;
        if (velocity == 0) return false;
        var previous = Start;
        ScrollTo(Start + velocity * VisibleDuration * .75 * Math.Clamp(elapsedSeconds, 0, .1));
        return Start != previous;
    }

    public void Clamp() => Start = Math.Clamp(Start, 0, Math.Max(0, ScrollDuration - VisibleDuration));

    public double TimeAtPixel(double x, double left, double width) => Math.Clamp(
        Start + Math.Clamp((x - left) / Math.Max(1, width), 0, 1) * VisibleDuration,
        0, Math.Max(ContentDuration, Start + VisibleDuration));
}
