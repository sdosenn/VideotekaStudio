using VideotekaStudio.App.Models;

internal static class TimelineInsertionChecks
{
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    public static void Run()
    {
        var media = new MediaInfo("source.mkv", "source.mkv", 720, 576, 25, 100, "ffv1", "tb", "PCM");
        var video = new ProjectClip(media) { HasAudio = false, SourceOut = 60 };
        var laterVideo = new ProjectClip(media) { HasAudio = false, TimelineStart = 70, SourceOut = 20 };
        var earlierAudio = new ProjectClip(media) { HasVideo = false, SourceOut = 2 };
        List<ProjectClip> clips = [video, earlierAudio, laterVideo];
        var audio = new ProjectClip(media) { HasVideo = false, SourceIn = 10, SourceOut = 14 };
        const double playhead = 12.345;
        var index = TimelineInsertion.InsertAudioAt(clips, audio, playhead);
        Check(index >= 0 && ReferenceEquals(clips[index], audio) && audio.TimelineStart == playhead &&
            video.TimelineStart == 0 && laterVideo.TimelineStart == 70 && earlierAudio.TimelineStart == 0,
            "Audio-only insertion must use the exact fractional playhead inside V1, not the overall timeline end, and move no existing clips.");
        Check(audio.SourceIn == 10 && audio.SourceOut == 14 && !audio.HasVideo && audio.HasAudio,
            "A1 insertion must retain source range and stream selection.");
        var adjacent = new ProjectClip(media) { HasVideo = false, SourceOut = 1 };
        Check(TimelineInsertion.InsertAudioAt(clips, adjacent, playhead + audio.Duration) >= 0 &&
            adjacent.TimelineStart == playhead + audio.Duration,
            "Touching an existing A1 endpoint must remain a valid insertion.");
        var count = clips.Count;
        var blocked = new ProjectClip(media) { HasVideo = false, SourceOut = 3 };
        Check(TimelineInsertion.InsertAudioAt(clips, blocked, playhead + .5) == -1 && clips.Count == count &&
            audio.TimelineStart == playhead && video.TimelineStart == 0,
            "Occupied A1 must be reported without silent relocation, overlap, ripple or changes to existing edits.");
        var empty = new List<ProjectClip>();
        var first = new ProjectClip(media) { HasVideo = false, SourceOut = 1 };
        Check(TimelineInsertion.InsertAudioAt(empty, first, 7) == 0 && first.TimelineStart == 7,
            "Even an empty timeline must insert A1 at the playhead, preserving an intentional leading gap.");
        Console.WriteLine("PASS: audio-only insertion at exact playhead, independent V1/A1 placement, source preservation, adjacent clips, occupied A1 rejection and empty-timeline gaps.");
    }
}
