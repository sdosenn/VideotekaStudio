namespace VideotekaStudio.App.Models;

public static class TimelineNavigation
{
    // Playback and scrubbing update the viewer; the inspector keeps the user's clip selection.
    public static int InspectorClipIndex(IReadOnlyList<ProjectClip> clips, int selectedIndex, double position) =>
        selectedIndex >= 0 && selectedIndex < clips.Count ? selectedIndex : ClipAtPosition(clips, position);

    public static int ClipAtPosition(IReadOnlyList<ProjectClip> clips, double position)
    {
        var clip = TimelineComposition.At(clips, position, true) ?? TimelineComposition.At(clips, position, false) ??
            TimelineComposition.AudioAt(clips, position, 2);
        for (var index = 0; index < clips.Count; index++)
            if (ReferenceEquals(clips[index], clip)) return index;
        return -1;
    }
}
