namespace VideotekaStudio.App.Models;

public static class TimelineInsertion
{
    // Audio placement is independent of V1. Reject occupied ranges instead of
    // silently appending elsewhere, hiding another clip or moving the video.
    public static int InsertAudioAt(List<ProjectClip> clips, ProjectClip audio, double position)
    {
        if (audio.HasVideo || !audio.HasAudio) throw new ArgumentException("Expected an audio-only clip.", nameof(audio));
        if (!double.IsFinite(position) || position < 0) throw new ArgumentOutOfRangeException(nameof(position));
        if (!TimelineComposition.IsAudioRangeFree(clips, audio.AudioTrack, position, position + audio.Duration)) return -1;
        audio.TimelineStart = position;
        var index = clips.FindIndex(other => other.TimelineStart > position);
        if (index < 0) index = clips.Count;
        clips.Insert(index, audio);
        return index;
    }
}
