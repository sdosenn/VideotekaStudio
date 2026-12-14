namespace VideotekaStudio.App.Models;

// "Apply all settings to every clip": copies the selected clip's look and sound to the other clips.
// Trims, timeline position and censor boxes stay per clip (boxes are drawn for one clip's picture and times).
public static class ClipSettings
{
    // Video settings go to every clip with video; audio settings to every clip on the same audio track,
    // so tape settings never land on A2 music. Returns how many other clips changed.
    public static int ApplyToAll(ProjectClip source, IEnumerable<ProjectClip> clips)
    {
        var changed = 0;
        foreach (var clip in clips)
        {
            if (ReferenceEquals(clip, source)) continue;
            var video = source.HasVideo && clip.HasVideo;
            var audio = source.HasAudio && clip.HasAudio && clip.AudioTrack == source.AudioTrack;
            if (video)
            {
                clip.Brightness = source.Brightness;
                clip.Contrast = source.Contrast;
                clip.Saturation = source.Saturation;
                clip.Denoise = source.Denoise;
                clip.NoiseProfile = source.NoiseProfile;
                clip.Intro = source.Intro;
                clip.IntroDuration = source.IntroDuration;
            }
            if (audio)
            {
                clip.AudioShiftMilliseconds = source.AudioShiftMilliseconds;
                clip.AudioGainDb = source.AudioGainDb;
                clip.AudioDenoise = source.AudioDenoise;
            }
            if (video || audio) changed++;
        }
        return changed;
    }
}
