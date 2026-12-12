using VideotekaStudio.App.Models;

internal static class TimelineReorderChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static void Run()
    {
        var media = new MediaInfo("tape.mkv", "tape.mkv", 720, 576, 25, 600, "ffv1", "tff", "PCM");
        ProjectClip Clip(double start, double length) => new(media) { TimelineStart = start, SourceIn = 100, SourceOut = 100 + length };
        // A [0,5], freed gap [5,10], B [10,15], C [15,20]
        var a = Clip(0, 5); var b = Clip(10, 5); var c = Clip(15, 5);
        ProjectClip[] clips = [a, b, c];
        Check(TimelineComposition.NearestFreeSlot(clips, c, 6).Start == 5,
            "A later clip dragged over its neighbour must drop into the freed gap before it.");
        Check(TimelineComposition.Fits(clips, c, 5) && !TimelineComposition.Fits(clips, c, 8),
            "A clip fits a gap only where it overlaps nothing on its tracks.");
        Check(TimelineComposition.NearestFreeSlot(clips, c, 13).Start == 15,
            "A drop over a neighbour must go to the nearest place the clip fits.");
        var tight = Clip(0, 5); var small = Clip(8, 5); var longer = Clip(20, 4);
        Check(TimelineComposition.NearestFreeSlot([tight, small, longer], longer, 6).Start == 13,
            "A gap too short for the clip must be skipped.");
        var music = new ProjectClip(media) { HasVideo = false, TimelineStart = 6, SourceOut = 2 };
        Check(TimelineComposition.NearestFreeSlot([a, b, c, music], c, 6).Start == 15,
            "A linked clip must not land where its audio would overlap an A1 clip.");
        music.AudioTrack = 2;
        Check(TimelineComposition.NearestFreeSlot([a, b, c, music], c, 6).Start == 5,
            "Clips on A2 must not block V1/A1 reordering.");
        Console.WriteLine("PASS: Timeline reordering: clips jump over neighbours into free gaps that fit on all their tracks.");
    }
}
