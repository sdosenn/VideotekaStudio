using Avalonia.Controls;
using Avalonia.Threading;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

namespace VideotekaStudio.App;

public partial class MainWindow
{
    private CancellationTokenSource? _denoiseRefresh;
    private bool _resumeAfterDenoise;

    private void CancelDenoiseRefresh()
    {
        _denoiseRefresh?.Cancel();
        _denoiseRefresh?.Dispose();
        _denoiseRefresh = null;
        _resumeAfterDenoise = false;
    }

    // The selected clip is already on screen with its own preset, so the preview needs no refresh.
    private void ApplyVideoDenoiseToAll_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (SelectedClip is not { HasVideo: true } source) return;
        var targets = _clips.Where(clip => clip.HasVideo && clip != source).ToList();
        foreach (var clip in targets)
        {
            clip.Denoise = source.Denoise;
            clip.NoiseProfile = source.NoiseProfile;
        }
        ExportStatusText.Text = targets.Count == 0 ? "No other V1 clips to apply denoise to."
            : $"Denoise applied to {targets.Count} other clip{(targets.Count == 1 ? "" : "s")}.";
        if (targets.Count > 0) ScheduleEditCheckpoint();
    }

        private async void DenoiseCombo_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingClipControls || DenoiseCombo is null || SelectedClip is not { HasVideo: true } clip) return;
        clip.Denoise = Hqdn3dService.Normalize(DenoiseFromIndex(DenoiseCombo.SelectedIndex));
        UpdateNoiseProfileControls();
        ScheduleEditCheckpoint();
        // Choosing the noise profile denoise measures the frame under the playhead right away.
        if (clip.Denoise == Hqdn3dPreset.NoiseProfile && NoiseProfileService.IsInstalled && !NoiseProfileService.HasProfile(clip.NoiseProfile))
        {
            NoiseProfileButton_OnClick(null, new Avalonia.Interactivity.RoutedEventArgs());
            return;
        }
        var resume = _preview.IsPlaying || _resumeAfterDenoise;
        CancelDenoiseRefresh();
        _resumeAfterDenoise = resume;
        _frameSeeks.Cancel();
        _preview.Stop();
        SetPlaybackIcon(false);
        _denoiseRefresh = new CancellationTokenSource();
        var token = _denoiseRefresh.Token;
        try
        {
            await Task.Delay(120, token);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested) return;
                if (_resumeAfterDenoise) PlayButton_OnClick(null, new Avalonia.Interactivity.RoutedEventArgs());
                else ScheduleFrameSeek(quickPreview: false);
            });
        }
        catch (OperationCanceledException) { }
    }

    // The combo lists the presets in enum order; NoiseProfile keeps value 9 so older projects load unchanged.
    private static int DenoiseIndex(Hqdn3dPreset preset) =>
        preset == Hqdn3dPreset.NoiseProfile ? 8 : (int)Hqdn3dService.Normalize(preset);

    private static Hqdn3dPreset DenoiseFromIndex(int index) => index == 8 ? Hqdn3dPreset.NoiseProfile : (Hqdn3dPreset)Math.Max(0, index);

    private bool _measuringNoise;

    private void UpdateNoiseProfileControls()
    {
        var clip = SelectedClip;
        NoiseProfileControls.IsVisible = clip is { HasVideo: true, Denoise: Hqdn3dPreset.NoiseProfile };
        if (!NoiseProfileControls.IsVisible) return;
        NoiseProfileButton.IsEnabled = NoiseProfileService.IsInstalled && !_measuringNoise;
        var sigma = NoiseProfileService.Sigma(clip!.NoiseProfile);
        NoiseProfileStatusText.Text =
            !NoiseProfileService.IsInstalled ? "Needs DFTTest: run tools/install-dfttest-threadsafe.sh" :
            _measuringNoise ? "Measuring noise…" :
            sigma.Length > 0 ? $"Noise measured · luma {sigma[0]:0.0}" +
                (sigma.Length > 2 ? $", chroma {sigma[1]:0.0} / {sigma[2]:0.0}" : "") +
                ". Shown when paused and used on export; playback shows the original." :
            "No noise profile yet. Put the playhead on a frame with plain surfaces and measure; otherwise export measures the middle of the clip.";
    }

    // A noise profile clip without a measurement would export unfiltered, so export measures the middle of each one
    // (once per source file) first.
    private async Task MeasureMissingNoiseProfilesAsync(CancellationToken token)
    {
        if (!NoiseProfileService.IsInstalled) return;
        var measured = new Dictionary<string, string>();
        foreach (var clip in _clips.Where(clip => clip is { HasVideo: true, Denoise: Hqdn3dPreset.NoiseProfile } &&
                                                  !NoiseProfileService.HasProfile(clip.NoiseProfile)).ToList())
        {
            if (!measured.TryGetValue(clip.Media.Path, out var id))
            {
                ExportStatusText.Text = $"Measuring noise in {clip.Media.FileName} for the noise profile denoise…";
                id = measured[clip.Media.Path] = await NoiseProfileService.MeasureAsync(clip.Media, clip.SourceIn + clip.Duration / 2,
                    token, ReadExportSettings());
            }
            clip.NoiseProfile = id;
        }
        if (measured.Count == 0) return;
        UpdateNoiseProfileControls();
        ScheduleEditCheckpoint();
    }

    private async void NoiseProfileButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_measuringNoise || SelectedClip is not { HasVideo: true } clip) return;
        var position = Timeline.Position >= clip.TimelineStart && Timeline.Position < clip.TimelineStart + clip.Duration
            ? clip.SourceIn + Timeline.Position - clip.TimelineStart : clip.SourceIn;
        _frameSeeks.Cancel();
        _preview.Stop();
        SetPlaybackIcon(false);
        _measuringNoise = true;
        UpdateNoiseProfileControls();
        try
        {
            var id = await NoiseProfileService.MeasureAsync(clip.Media, position, CancellationToken.None, ReadExportSettings());
            if (id != clip.NoiseProfile)
            {
                clip.NoiseProfile = id;
                ScheduleEditCheckpoint();
            }
            ExportStatusText.Text = "Noise profile measured.";
        }
        catch (Exception exception)
        {
            ExportStatusText.Text = $"Noise profile: {exception.Message}";
        }
        finally
        {
            _measuringNoise = false;
            UpdateNoiseProfileControls();
            ScheduleFrameSeek(quickPreview: false);
        }
    }
}
