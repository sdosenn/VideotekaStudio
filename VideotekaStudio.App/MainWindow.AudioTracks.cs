using Avalonia.Interactivity;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

namespace VideotekaStudio.App;

public partial class MainWindow
{
    // Indexed by audio track number - 1; shared with the timeline so muted lanes are dimmed.
    private readonly bool[] _mutedAudioTracks = new bool[TimelineComposition.AudioTrackCount];

    private bool IsAudioTrackMuted(int track) => _mutedAudioTracks.ElementAtOrDefault(track - 1);

    private void SetAudioTrackMutes(bool a1, bool a2)
    {
        _mutedAudioTracks[0] = a1;
        _mutedAudioTracks[1] = a2;
        if (MuteA1Button is null || MuteA2Button is null) return;
        MuteA1Button.IsChecked = a1;
        MuteA2Button.IsChecked = a2;
        Timeline.MutedAudioTracks = _mutedAudioTracks;
        Timeline.InvalidateVisual();
    }

    private void MuteAudioTrackButton_OnClick(object? sender, RoutedEventArgs e)
    {
        SetAudioTrackMutes(MuteA1Button.IsChecked == true, MuteA2Button.IsChecked == true);
        ScheduleEditCheckpoint();
        UpdateVu(_position);
        SchedulePlaybackRestartForAudioChange();
    }

    // Audio of one timeline clip as heard from a timeline position, or null when it is muted or absent.
    private PreviewAudio? PreviewAudioAt(ProjectClip? audio, double timelinePosition)
    {
        if (audio is null || IsAudioTrackMuted(audio.AudioTrack)) return null;
        var audioPosition = AudioTiming.SourcePosition(audio.SourceIn + timelinePosition - audio.TimelineStart,
            audio.SourceIn, audio.AudioIn, audio.AudioLinked, audio.AudioShiftMilliseconds);
        var audioMinimum = AudioTiming.SourceStart(audio.AudioLinked, audio.AudioIn);
        var audioStart = Math.Max(audioMinimum, audioPosition);
        var audioDelay = (int)Math.Round(Math.Max(0, audioMinimum - audioPosition) * 1000);
        var audioEnd = AudioTiming.SourceEnd(audio.AudioLinked, audio.AudioOut, audio.Media.DurationSeconds);
        return new PreviewAudio(audio.Media.Path, audioStart, Math.Max(0, audioEnd - audioStart), audioDelay,
            audio.AudioGainDb, audio.AudioDenoise);
    }

    private void UpdateAudioTrackText(ProjectClip clip) =>
        SelectedAudioTrackText.Text = clip.HasAudio ? $"A{clip.AudioTrack} · {clip.Media.FileName}" : "No audio in this timeline clip";
}
