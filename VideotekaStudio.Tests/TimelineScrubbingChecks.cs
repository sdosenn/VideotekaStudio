using VideotekaStudio.App.Models;

internal static class TimelineScrubbingChecks
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

    public static void Run()
    {
        var media = new MediaInfo("source", "source", 720, 576, 25, 100, "ffv1", "tb", "PCM");
        var video = new ProjectClip(media) { HasAudio = false, TimelineStart = 5, SourceIn = 7, SourceOut = 17 };
        var audio = new ProjectClip(media) { HasVideo = false, TimelineStart = 2, SourceIn = 20, SourceOut = 28 };
        ProjectClip[] clips = [video, audio];
        const double tolerance = .08;
        foreach (var edge in new[] { 2d, 5d, 10d, 15d })
        foreach (var delta in new[] { -.05, .05 })
            Check(TimelineSnapping.SnapPosition(edge + delta, clips, tolerance, 100, true) == edge,
                "Playhead must snap from either side to actual V1/A1 timeline boundaries, not source In/Out.");
        Check(TimelineSnapping.SnapPosition(14.95, clips, tolerance, 100, false) == 14.95 &&
            TimelineSnapping.SnapPosition(14.8, clips, tolerance, 100, true) == 14.8 &&
            TimelineSnapping.SnapPosition(14.95, clips, .008, 100, true) == 14.95,
            "Magnet off, distant edges and high zoom must preserve free scrubbing.");
        var closest = new ProjectClip(media) { HasAudio = false, TimelineStart = 15.04, SourceOut = 2 };
        Check(TimelineSnapping.SnapPosition(15.035, [video, closest], tolerance, 100, true) == 15.04,
            "The nearest boundary across tracks must win when snap targets are close together.");
        var playhead = TimelineSnapping.SnapPosition(14.95, clips, tolerance, 100, true);
        Check(TimelineSnapping.SnapMove(7.05, audio.Duration, playhead, tolerance, 0, 100, true) == 7 &&
            TimelineSnapping.SnapEdge(14.95, playhead, tolerance, 0, 100, true) == 15 &&
            video.SourceIn == 7 && video.SourceOut == 17 && audio.TimelineStart == 2,
            "A snapped playhead must provide an exact shared target for A1 move/trim without changing existing clips.");

        var view = new TimelineViewport();
        view.SetContentDuration(100, true);
        view.Restore(20, 10);
        Check(!view.ScrollWhileScrubbing(512, 12, 1000, .033) && view.Start == 20,
            "Scrubbing in the middle must not shift the viewport.");
        var before = view.TimeAtPixel(1012, 12, 1000);
        for (var tick = 0; tick < 30; tick++) view.ScrollWhileScrubbing(1012, 12, 1000, 1d / 30);
        Check(Math.Abs(view.Start - 27.5) < 1e-9 && view.TimeAtPixel(1012, 12, 1000) > before,
            "Holding the pointer still at the right edge must continuously advance the viewport and scrub target.");
        for (var tick = 0; tick < 30; tick++) view.ScrollWhileScrubbing(12, 12, 1000, 1d / 30);
        Check(Math.Abs(view.Start - 20) < 1e-9, "The left edge must scroll symmetrically back toward the start.");
        var slowStart = view.Start;
        view.ScrollWhileScrubbing(990, 12, 1000, .033);
        var slow = view.Start - slowStart;
        var fastStart = view.Start;
        view.ScrollWhileScrubbing(1100, 12, 1000, .033);
        Check(view.Start - fastStart > slow && slow > 0,
            "Approaching the edge should accelerate smoothly, with bounded speed outside the control.");
        view.ScrollTo(0);
        Check(!view.ScrollWhileScrubbing(-1000, 12, 1000, .1) && view.Start == 0,
            "Edge scrolling must stop exactly at timeline start.");
        view.ScrollTo(double.MaxValue);
        Check(!view.ScrollWhileScrubbing(2000, 12, 1000, .1) && view.Start == view.ScrollDuration - view.VisibleDuration,
            "Edge scrolling must stop exactly at the existing scroll limit without extending it forever.");
        view.Restore(90, 10);
        var range = view.ScrollDuration;
        for (var tick = 0; tick < 60; tick++) view.ScrollWhileScrubbing(1012, 12, 1000, 1d / 30);
        Check(view.Start > 100 && view.ScrollDuration == range && view.VisibleDuration == 10,
            "Autoscroll must preserve zoom and the existing empty timeline space after the last clip.");
        Console.WriteLine("PASS: playhead snaps to V1/A1 starts/ends, shared audio alignment targets, magnet/zoom/nearest-edge behavior, stationary-pointer autoscroll, acceleration, both limits and stable zoom/range.");
    }
}
