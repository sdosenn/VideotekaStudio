using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

namespace VideotekaStudio.App;

public partial class MainWindow
{
    private TransportShortcutRouter? _transportShortcuts;
    private bool _fullscreenPreview;
    private WindowState _windowStateBeforeFullscreen;
    private IInputElement? _focusBeforeFullscreen;

    private void InitializeTransportShortcuts()
    {
        _transportShortcuts = new TransportShortcutRouter(this,
            source => IsEditingText(source) || IsEditingText(FocusManager?.GetFocusedElement()),
            () => _fullscreenPreview, ExecuteTransportAction);
        Deactivated += (_, _) => _transportShortcuts.ResetPressedKeys();
        Closing += (_, _) => _transportShortcuts.Dispose();
    }

    private static bool IsEditingText(object? source) => source is Control control &&
        (control is TextBox or NumericUpDown || control.GetVisualAncestors().Any(parent => parent is TextBox or NumericUpDown));

    private void ExecuteTransportAction(TransportAction action)
    {
        switch (action)
        {
            case TransportAction.PlayPause:
                PlayButton_OnClick(null, new RoutedEventArgs());
                break;
            case TransportAction.ToggleFullscreen:
                ToggleFullscreenPreview();
                break;
            case TransportAction.ExitFullscreen:
                SetFullscreenPreview(false);
                break;
        }
    }

    private void FullscreenPreviewButton_OnClick(object? sender, RoutedEventArgs e) => ToggleFullscreenPreview();
    private void ExitFullscreenPreviewButton_OnClick(object? sender, RoutedEventArgs e) => SetFullscreenPreview(false);

    private void ToggleFullscreenPreview()
    {
        if (StartupOverlay.IsVisible) return;
        SetFullscreenPreview(!_fullscreenPreview);
    }

    private void SetFullscreenPreview(bool enabled)
    {
        if (_fullscreenPreview == enabled) return;
        _fullscreenPreview = enabled;
        if (enabled)
        {
            _focusBeforeFullscreen = FocusManager?.GetFocusedElement();
            _windowStateBeforeFullscreen = WindowState;
            PreviewHost.Child = null;
            FullscreenPreviewHost.Child = ProjectCanvas;
            FullscreenPreviewOverlay.IsVisible = true;
            FrameOverlay.IsVisible = false;
            WindowState = WindowState.FullScreen;
            FullscreenExitButton.Focus();
        }
        else
        {
            FullscreenPreviewHost.Child = null;
            PreviewHost.Child = ProjectCanvas;
            FullscreenPreviewOverlay.IsVisible = false;
            WindowState = _windowStateBeforeFullscreen;
            FrameOverlay.IsVisible = TimelineComposition.At(_clips, Timeline.Position, true) is not null && PreviewImage.Opacity > 0;
            _focusBeforeFullscreen?.Focus();
            _focusBeforeFullscreen = null;
        }
        RefreshWatermarkPreview();
        UpdateCensorOverlay();
    }

    private async Task StopAndReturnToStartAsync()
    {
        CancelDenoiseRefresh();
        _frameSeeks.Cancel();
        _audioSettingsCancellation?.Cancel();
        _preview.Stop();
        SetPlaybackIcon(false);
        SetVu(0, 0);
        Timeline.ScrollTo(0);
        var firstClipIndex = FindClipAtTimelinePosition(0);
        if (firstClipIndex >= 0)
        {
            var inspectorIndex = TimelineNavigation.InspectorClipIndex(_clips, _selectedClipIndex, 0);
            if (inspectorIndex != _selectedClipIndex) SelectClip(inspectorIndex, seekToStart: false);
            Timeline.Position = 0;
            var selected = SelectedClip!;
            _position = Math.Clamp(selected.SourceIn - selected.TimelineStart, selected.SourceIn, selected.SourceOut);
            CurrentTimeText.Text = FormatTime(_position);
            PreviewPlaceholder.IsVisible = false;
            PreviewImage.Opacity = 1;
            await ShowCurrentFrameAsync();
        }
        else
        {
            Timeline.Position = 0;
            Timeline_OnPositionChanged(Timeline, 0);
            if (_clips.Count == 0) PreviewPlaceholder.IsVisible = true;
        }
    }
}
