using Avalonia.Controls;
using Avalonia.Interactivity;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

namespace VideotekaStudio.App;

public partial class MainWindow
{
    private bool _loadingAudioDenoise;
    private CancellationTokenSource? _audioProfileCancellation;

    private void LoadAudioDenoiseControls(ProjectClip? clip)
    {
        if (AudioDenoisePanel is null) return;
        _loadingAudioDenoise = true;
        try
        {
            var settings = clip?.AudioDenoise ?? new();
            var uvr = settings.Method == AudioDenoiseMethod.UvrDenoiseDebleed;
            // UVR can be enabled before it is installed: export offers the one-time download.
            var available = uvr || settings.HasProfile;
            AudioDenoisePanel.IsEnabled = clip is { HasAudio: true };
            AudioDenoiseMethodCombo.SelectedIndex = uvr ? 1 : 0;
            SpectralDenoiseControls.IsVisible = SpectralDenoiseSettings.IsVisible = SpectralDenoiseHint.IsVisible = !uvr;
            UvrDenoiseControls.IsVisible = uvr;
            AudioDenoiseEnabled.IsEnabled = available;
            ApplyAudioDenoiseToAllButton.IsEnabled = available;
            AudioDenoiseEnabled.IsChecked = settings.Enabled && available;
            AudioNoiseReductionInput.Value = (decimal)settings.ReductionDb;
            AudioNoiseSensitivityInput.Value = (decimal)settings.Sensitivity;
            AudioNoiseSmoothingInput.Value = settings.SmoothingBins;
            AudioNoiseStartInput.Value = (decimal)(settings.HasProfile ? settings.ProfileStart : clip is null ? 0 : clip.AudioLinked ? clip.SourceIn : clip.AudioIn);
            AudioNoiseDurationInput.Value = (decimal)(settings.HasProfile ? Math.Clamp(settings.ProfileDuration, .25, 10) : 1);
            AudioNoiseProfileText.Text = settings.HasProfile
                ? $"Profile: {settings.ProfileStart:0.000}s + {settings.ProfileDuration:0.00}s · saved with clip"
                : "No noise profile";
            UpdateUvrDenoiseStatus(clip);
        }
        finally { _loadingAudioDenoise = false; }
    }

    // UVR runs only when exporting; the cleaned file it leaves behind is then also used by preview.
    private void UpdateUvrDenoiseStatus(ProjectClip? clip)
    {
        if (clip is not { HasAudio: true, AudioDenoise.Method: AudioDenoiseMethod.UvrDenoiseDebleed }) return;
        var path = clip.Media.Path;
        UvrDenoiseStatusText.Text =
            !UvrDenoiseService.IsInstalled ? "Not installed yet: export offers a one-time download (about 1.5 GB)."
            : UvrDenoiseService.CachedPath(path) is not null ? "Cleaned audio ready · preview plays it."
            : UvrDenoiseService.IsRunning(path) ? "Cleaning audio for export…"
            : clip.AudioDenoise.Enabled ? "Cleaned during export. Preview plays the original until then."
            : "Enable to clean this clip's audio during export.";
    }

    private void AudioDenoiseMethodCombo_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingAudioDenoise || AudioDenoiseMethodCombo is null || SelectedClip is not { HasAudio: true } clip) return;
        clip.AudioDenoise = clip.AudioDenoise with
        {
            Method = AudioDenoiseMethodCombo.SelectedIndex == 1 ? AudioDenoiseMethod.UvrDenoiseDebleed : AudioDenoiseMethod.Spectral
        };
        LoadAudioDenoiseControls(clip);
        UpdateAudioDenoiseSettings();
    }

    private void AudioNoiseAtPlayhead_OnClick(object? sender, RoutedEventArgs e)
    {
        if (SelectedClip is not { HasAudio: true } clip) return;
        var position = AudioTiming.SourcePosition(clip.SourceIn + Timeline.Position - clip.TimelineStart,
            clip.SourceIn, clip.AudioIn, clip.AudioLinked, clip.AudioShiftMilliseconds);
        AudioNoiseStartInput.Value = (decimal)Math.Clamp(position, 0, Math.Max(0, clip.Media.DurationSeconds - .25));
    }

    private async void LearnAudioNoise_OnClick(object? sender, RoutedEventArgs e)
    {
        if (SelectedClip is not { HasAudio: true } clip) return;
        _audioProfileCancellation?.Cancel();
        using var cancel = new CancellationTokenSource();
        _audioProfileCancellation = cancel;
        LearnAudioNoiseButton.IsEnabled = false;
        AudioNoiseProfileText.Text = "Learning noise profile…";
        try
        {
            var learned = await AudioDenoiseService.LearnAsync(clip.Media.Path, (double)(AudioNoiseStartInput.Value ?? 0),
                (double)(AudioNoiseDurationInput.Value ?? 1), clip.AudioDenoise, cancel.Token);
            if (!_clips.Contains(clip) || cancel.IsCancellationRequested) return;
            clip.AudioDenoise = clip.AudioDenoise with
            {
                Enabled = true, NoisePower = learned.NoisePower,
                ProfileStart = learned.ProfileStart, ProfileDuration = learned.ProfileDuration
            };
            ScheduleEditCheckpoint();
            if (SelectedClip == clip) LoadAudioDenoiseControls(clip);
            SchedulePlaybackRestartForAudioChange();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (SelectedClip == clip) AudioNoiseProfileText.Text = "Profile error: " + error.Message; }
        finally
        {
            if (ReferenceEquals(_audioProfileCancellation, cancel)) _audioProfileCancellation = null;
            LearnAudioNoiseButton.IsEnabled = true;
        }
    }

    // The learned profile is a spectrum, not a source reference, so it carries over to clips of other files.
    private void ApplyAudioDenoiseToAll_OnClick(object? sender, RoutedEventArgs e)
    {
        if (SelectedClip is not { HasAudio: true } source ||
            !(source.AudioDenoise.HasProfile || source.AudioDenoise.Method == AudioDenoiseMethod.UvrDenoiseDebleed)) return;
        var targets = _clips.Where(clip => clip.HasAudio && clip != source).ToList();
        foreach (var clip in targets) clip.AudioDenoise = source.AudioDenoise;
        ExportStatusText.Text = targets.Count == 0 ? "No other audio clips to apply noise reduction to."
            : $"Audio noise reduction applied to {targets.Count} other clip{(targets.Count == 1 ? "" : "s")}.";
        if (targets.Count == 0) return;
        ScheduleEditCheckpoint();
        SchedulePlaybackRestartForAudioChange();
    }

    private void AudioDenoiseEnabled_OnChanged(object? sender, RoutedEventArgs e) => UpdateAudioDenoiseSettings();
    private void AudioDenoiseSetting_OnChanged(object? sender, NumericUpDownValueChangedEventArgs e) => UpdateAudioDenoiseSettings();
    private void UpdateAudioDenoiseSettings()
    {
        if (_loadingAudioDenoise || AudioNoiseReductionInput is null || AudioNoiseSensitivityInput is null ||
            AudioNoiseSmoothingInput is null || SelectedClip is not { HasAudio: true } clip) return;
        var uvr = clip.AudioDenoise.Method == AudioDenoiseMethod.UvrDenoiseDebleed;
        clip.AudioDenoise = clip.AudioDenoise with
        {
            Enabled = AudioDenoiseEnabled.IsChecked == true && (uvr || clip.AudioDenoise.HasProfile),
            ReductionDb = (double)(AudioNoiseReductionInput.Value ?? 12),
            Sensitivity = (double)(AudioNoiseSensitivityInput.Value ?? 6),
            SmoothingBins = (int)(AudioNoiseSmoothingInput.Value ?? 3)
        };
        UpdateUvrDenoiseStatus(clip);
        ScheduleEditCheckpoint();
        SchedulePlaybackRestartForAudioChange();
    }
}
