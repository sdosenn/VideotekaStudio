using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

namespace VideotekaStudio.App;

public partial class MainWindow
{
    private PreviewFrameEventArgs? _lastPreviewFrame;

    private void LoadVideoColorControls(ProjectClip? clip)
    {
        VideoColorPanel.IsEnabled = clip is { HasVideo: true };
        SelectedVideoColorText.Text = clip is { HasVideo: true } ? $"V1 · {clip.DisplayName}" : "Select a V1 clip";
        BrightnessSlider.Value = (clip?.Brightness ?? 0) * 100;
        ContrastSlider.Value = (clip?.Contrast ?? 1) * 100;
        SaturationSlider.Value = (clip?.Saturation ?? 1) * 100;
        DenoiseCombo.SelectedIndex = DenoiseIndex(clip?.Denoise ?? Hqdn3dPreset.Off);
        UpdateNoiseProfileControls();
        IntroEffectCombo.SelectedIndex = (int)IntroEffects.Normalize(clip?.Intro ?? IntroEffect.None);
        IntroDurationSlider.Value = IntroEffects.ClampDuration(clip?.IntroDuration ?? 1);
        UpdateIntroControls();
        LoadCensorControls(clip);
        LoadAudioDenoiseControls(clip);
    }

    private void VideoColorSlider_OnValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (BrightnessSlider is null || ContrastSlider is null || SaturationSlider is null || BrightnessText is null || ContrastText is null || SaturationText is null) return;
        BrightnessText.Text = $"{BrightnessSlider.Value:+0;-0;0}%";
        ContrastText.Text = $"{ContrastSlider.Value:0}%";
        SaturationText.Text = $"{SaturationSlider.Value:0}%";
        if (_loadingClipControls || SelectedClip is not { HasVideo: true } clip) return;
        clip.Brightness = VideoColorAdjustment.ClampBrightness(BrightnessSlider.Value / 100);
        clip.Contrast = VideoColorAdjustment.ClampContrast(ContrastSlider.Value / 100);
        clip.Saturation = VideoColorAdjustment.ClampSaturation(SaturationSlider.Value / 100);
        ScheduleEditCheckpoint();
        if (_lastPreviewFrame is { } frame) PaintPreviewFrame(frame);
    }

    private void ApplyAllClipSettings_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (SelectedClip is not { } source)
        {
            ExportStatusText.Text = "Select a clip first.";
            return;
        }
        var count = ClipSettings.ApplyToAll(source, _clips);
        ExportStatusText.Text = count == 0 ? "No other clips to apply the settings to."
            : $"All settings of {source.DisplayName} applied to {count} other clip{(count == 1 ? "" : "s")}.";
        if (count == 0) return;
        ScheduleEditCheckpoint();
        SchedulePlaybackRestartForAudioChange();
        if (_lastPreviewFrame is { } frame) PaintPreviewFrame(frame);
    }

    private void ResetVideoColor_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (SelectedClip is not { HasVideo: true }) return;
        BrightnessSlider.Value = 0;
        ContrastSlider.Value = 100;
        SaturationSlider.Value = 100;
    }

    private void ApplyVideoColorToAll_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (SelectedClip is not { HasVideo: true } source) return;
        var targets = _clips.Where(clip => clip.HasVideo && clip != source).ToList();
        foreach (var clip in targets)
        {
            clip.Brightness = source.Brightness;
            clip.Contrast = source.Contrast;
            clip.Saturation = source.Saturation;
        }
        ExportStatusText.Text = targets.Count == 0 ? "No other V1 clips to apply color to."
            : $"Color applied to {targets.Count} other clip{(targets.Count == 1 ? "" : "s")}.";
        if (targets.Count == 0) return;
        ScheduleEditCheckpoint();
        if (_lastPreviewFrame is { } frame) PaintPreviewFrame(frame);
    }

    private void PaintPreviewFrame(PreviewFrameEventArgs frame)
    {
        if (frame.SourcePath != _previewSourcePath) return;
        if (_previewWidth != frame.Width || _previewHeight != frame.Height)
        {
            _previewBitmap.Dispose();
            _previewWidth = frame.Width;
            _previewHeight = frame.Height;
            _previewBitmap = new WriteableBitmap(new PixelSize(_previewWidth, _previewHeight),
                new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            PreviewImage.Source = _previewBitmap;
        }
        var video = TimelineComposition.At(_clips, Timeline.Position, true);
        var pixels = VideoColorAdjustment.ApplyBgra(frame.Pixels, video?.Brightness ?? 0, video?.Contrast ?? 1, video?.Saturation ?? 1);
        if (video is not null)
            pixels = Censors.ApplyBgra(pixels, frame.Width, frame.Height, video.Censors,
                video.SourceIn + Timeline.Position - video.TimelineStart);
        using var frameBuffer = _previewBitmap.Lock();
        var sourceStride = frame.Width * 4;
        if (frameBuffer.RowBytes == sourceStride)
            Marshal.Copy(pixels, 0, frameBuffer.Address, pixels.Length);
        else
            for (var row = 0; row < frame.Height; row++)
                Marshal.Copy(pixels, row * sourceStride, frameBuffer.Address + row * frameBuffer.RowBytes, sourceStride);
        PreviewImage.InvalidateVisual();
        UpdateIntroPreview();
        UpdateCensorOverlay();
    }

    private void IntroEffectCombo_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (IntroEffectCombo is null || IntroDurationSlider is null) return;
        UpdateIntroControls();
        if (_loadingClipControls || SelectedClip is not { HasVideo: true } clip) return;
        var effect = IntroEffects.Normalize((IntroEffect)Math.Max(0, IntroEffectCombo.SelectedIndex));
        if (effect == clip.Intro) return;
        clip.Intro = effect;
        // Each preset starts from its own natural length; the slider fine-tunes it.
        if (effect != IntroEffect.None) IntroDurationSlider.Value = IntroEffects.DefaultDuration(effect);
        clip.IntroDuration = IntroEffects.ClampDuration(IntroDurationSlider.Value);
        ScheduleEditCheckpoint();
        UpdateIntroPreview();
    }

    private void IntroDurationSlider_OnValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (IntroDurationInput is null) return;
        var seconds = (decimal)Math.Round(IntroDurationSlider.Value, 1);
        if (IntroDurationInput.Value != seconds) IntroDurationInput.Value = seconds;
        if (_loadingClipControls || SelectedClip is not { HasVideo: true } clip) return;
        clip.IntroDuration = IntroEffects.ClampDuration(IntroDurationSlider.Value);
        ScheduleEditCheckpoint();
        UpdateIntroPreview();
    }

    private void IntroDurationInput_OnValueChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        // The slider owns the clip value; typed seconds just move it.
        if (IntroDurationSlider is null || e.NewValue is not { } seconds) return;
        var value = IntroEffects.ClampDuration((double)seconds);
        if (Math.Abs(IntroDurationSlider.Value - value) > 1e-9) IntroDurationSlider.Value = value;
    }

    private void UpdateIntroControls()
    {
        if (IntroDurationPanel is not null) IntroDurationPanel.IsEnabled = IntroEffectCombo.SelectedIndex > 0;
    }

    private void UpdateIntroPreview()
    {
        var video = TimelineComposition.At(_clips, Timeline.Position, true);
        var frame = video is null ? IntroFrame.Full
            : IntroEffects.At(video.Intro, video.IntroDuration, Timeline.Position - video.TimelineStart);
        IntroOverlay.Show(frame, _projectCropLeft, _projectCropTop, _projectCropWidth, _projectCropHeight);
    }
}
