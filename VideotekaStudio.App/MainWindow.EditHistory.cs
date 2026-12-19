using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

namespace VideotekaStudio.App;

public partial class MainWindow
{
    private sealed record EditSnapshot(ProjectDocument Project, ProjectClip[] Assets,
        int SelectedIndex, double Playhead, string Key);
    private readonly EditHistory<EditSnapshot> _editHistory = new(snapshot => snapshot.Key);
    private bool _restoringEditHistory;
    private bool _editGestureActive;
    private bool _historyReady;
    private bool _syncingTimelineScroll;
    private bool _editorBusy;

    private void InitializeEditHistory()
    {
        Timeline.ViewChanged += UpdateTimelineScroll;
        AddHandler(PointerPressedEvent, (_, _) =>
        {
            CommitEdit();
            _editGestureActive = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, (_, _) =>
        {
            _editGestureActive = false;
            ScheduleEditCheckpoint();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, (_, _) =>
        {
            _editGestureActive = false;
            ScheduleEditCheckpoint();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(LostFocusEvent, (_, _) => ScheduleEditCheckpoint(), RoutingStrategies.Bubble);
        Timeline.EditStarted += () => _editGestureActive = true;
        Timeline.EditCompleted += () =>
        {
            _editGestureActive = false;
            ScheduleEditCheckpoint();
        };
        ResetEditHistory();
        UpdateTimelineScroll();
    }

    private EditSnapshot CaptureEditSnapshot()
    {
        var project = CreateProjectDocument();
        var selectedIndex = project.SelectedClipIndex;
        var playhead = project.PlayheadPosition;
        // Navigation and saving are not editing operations.
        project.Name = string.Empty;
        project.SavedAtUtc = DateTimeOffset.UnixEpoch;
        project.SelectedClipIndex = -1;
        project.PlayheadPosition = 0;
        project.TimelineViewStart = 0;
        project.TimelineViewDuration = 0;
        // These export fields mirror the selected clip, which has its own state.
        project.ExportSettings.AudioShiftMilliseconds = 0;
        project.ExportSettings.AudioGainDb = 0;
        return new EditSnapshot(project, _mediaPool.ToArray(), selectedIndex, playhead,
            JsonSerializer.Serialize(project));
    }

    private void ResetEditHistory()
    {
        _editGestureActive = false;
        _historyReady = true;
        _editHistory.Reset(CaptureEditSnapshot());
        UpdateHistoryMenu();
    }

    private void CommitEdit()
    {
        if (!_historyReady || _restoringEditHistory || _editGestureActive || _editorBusy || _screenshotsBusy) return;
        _editHistory.Record(CaptureEditSnapshot());
        SaveExportPreferences();
        UpdateHistoryMenu();
    }

    private void ScheduleEditCheckpoint()
    {
        if (!_historyReady || _restoringEditHistory) return;
        Dispatcher.UIThread.Post(CommitEdit);
    }

    private void UpdateHistoryMenu()
    {
        UndoMenuItem.IsEnabled = !_restoringEditHistory && !_editorBusy && !_screenshotsBusy && _editHistory.CanUndo;
        RedoMenuItem.IsEnabled = !_restoringEditHistory && !_editorBusy && !_screenshotsBusy && _editHistory.CanRedo;
    }

    private void UpdateTimelineScroll()
    {
        _syncingTimelineScroll = true;
        TimelineScrollBar.Maximum = Math.Max(0, Timeline.ScrollDuration - Timeline.VisibleDuration);
        TimelineScrollBar.ViewportSize = Timeline.VisibleDuration;
        TimelineScrollBar.SmallChange = Timeline.VisibleDuration * 0.1;
        TimelineScrollBar.LargeChange = Timeline.VisibleDuration * 0.9;
        TimelineScrollBar.Value = Timeline.ViewStart;
        _syncingTimelineScroll = false;
    }

    private void TimelineScrollBar_OnValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_syncingTimelineScroll && Timeline is not null) Timeline.ScrollTo(e.NewValue);
    }

    private async void UndoMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        _editGestureActive = false;
        await ReplayEditAsync(redo: false);
    }

    private async void RedoMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        _editGestureActive = false;
        await ReplayEditAsync(redo: true);
    }

    private async Task ReplayEditAsync(bool redo)
    {
        if (_restoringEditHistory || _editorBusy || _screenshotsBusy || _editGestureActive) return;
        CommitEdit();
        if (redo ? !_editHistory.CanRedo : !_editHistory.CanUndo) return;
        var snapshot = redo ? _editHistory.Redo() : _editHistory.Undo();
        _restoringEditHistory = true;
        IsEnabled = false;
        UpdateHistoryMenu();
        var viewStart = Timeline.ViewStart;
        var viewDuration = Timeline.VisibleDuration;
        var restoredScreenshots = new List<ProjectScreenshot>();
        var reusedImages = new HashSet<Bitmap>();
        Bitmap? restoredWatermark = null;
        var stateApplied = false;
        try
        {
            // Prepare images before replacing the current editor state.
            foreach (var saved in snapshot.Project.Screenshots)
            {
                var screenshot = new ProjectScreenshot
                {
                    SourcePath = saved.SourcePath, PositionSeconds = saved.PositionSeconds,
                    OffsetX = saved.OffsetX, OffsetY = saved.OffsetY, Zoom = saved.Zoom,
                    ClipId = saved.ClipId, Processing = saved.Processing
                };
                var existing = _screenshots.FirstOrDefault(item => item.SourcePath == saved.SourcePath &&
                    item.PositionSeconds == saved.PositionSeconds && item.Thumbnail is not null &&
                    JsonSerializer.Serialize(item.Processing) == JsonSerializer.Serialize(saved.Processing));
                screenshot.Thumbnail = existing?.Thumbnail ?? await _screenshotService.CreateThumbnailAsync(screenshot);
                if (existing?.Thumbnail is { } reusedImage) reusedImages.Add(reusedImage);
                restoredScreenshots.Add(screenshot);
            }
            if (snapshot.Project.Watermark is { } watermark)
                restoredWatermark = new Bitmap(watermark.ImagePath);
            CancelDenoiseRefresh();
            _preview.Stop();
            SetPlaybackIcon(false);
            _frameSeeks.Cancel();
            _audioSettingsCancellation?.Cancel();
            var project = snapshot.Project;
            _mediaPool.Clear();
            _mediaPool.AddRange(snapshot.Assets);
            SetAudioTrackMutes(project.MuteA1, project.MuteA2);
            _clips.Clear();
            var assets = snapshot.Assets.ToDictionary(asset => asset.Media.Path, StringComparer.Ordinal);
            foreach (var saved in project.TimelineClips)
            {
                var asset = assets[saved.SourcePath];
                _clips.Add(new ProjectClip(asset.Media)
                {
                    Id = saved.Id == Guid.Empty ? Guid.NewGuid() : saved.Id,
                    Thumbnail = asset.Thumbnail, AudioAnalysis = asset.AudioAnalysis,
                    TimelineStart = saved.TimelineStart, SourceIn = saved.SourceIn, SourceOut = saved.SourceOut,
                    HasVideo = saved.HasVideo, HasAudio = saved.HasAudio,
                    AudioIn = saved.AudioIn, AudioOut = saved.AudioOut, AudioLinked = saved.AudioLinked, AudioTrack = saved.AudioTrack,
                    Denoise = saved.Denoise, NoiseProfile = saved.NoiseProfile, Brightness = saved.Brightness, Contrast = saved.Contrast, Saturation = saved.Saturation,
                    Intro = saved.Intro, IntroDuration = saved.IntroDuration, Censors = Censors.Clone(saved.Censors),
                    AudioShiftMilliseconds = saved.AudioShiftMilliseconds, AudioGainDb = saved.AudioGainDb,
                    AudioDenoise = saved.AudioDenoise ?? new()
                });
            }
            foreach (var screenshot in _screenshots)
                if (screenshot.Thumbnail is { } image && !reusedImages.Contains(image)) image.Dispose();
            _screenshots.Clear();
            _screenshots.AddRange(restoredScreenshots);
            restoredScreenshots.Clear();
            ReleaseWatermarkImage();
            _watermark = project.Watermark is { } savedWatermark ? new WatermarkSettings
            {
                ImagePath = savedWatermark.ImagePath, Image = restoredWatermark,
                PixelWidth = restoredWatermark!.PixelSize.Width, PixelHeight = restoredWatermark.PixelSize.Height,
                CenterX = savedWatermark.CenterX, CenterY = savedWatermark.CenterY,
                Width = savedWatermark.Width, RotationDegrees = savedWatermark.RotationDegrees
            } : null;
            restoredWatermark = null;
            _thumbnailDividerPath = project.ThumbnailDividerPath;
            _thumbnailDividerScale = project.ThumbnailDividerScale;
            _thumbnailSplits = project.ThumbnailSplits;
            _thumbnailWatermarkEnabled = project.ThumbnailWatermarkEnabled;
            _thumbnailWatermarkHeightScale = project.ThumbnailWatermarkHeightScale;
            _thumbnailWatermarkCropLeft = project.ThumbnailWatermarkCropLeft;
            _thumbnailWatermarkCropRight = project.ThumbnailWatermarkCropRight;
            _thumbnailWatermarkCropTop = project.ThumbnailWatermarkCropTop;
            _thumbnailWatermarkCropBottom = project.ThumbnailWatermarkCropBottom;
            _thumbnailWatermarkVerticalOffset = project.ThumbnailWatermarkVerticalOffset;
            _captureInputGainDb = project.CaptureInputGainDb;
            ApplyExportSettings(project.ExportSettings);
            var frame = project.OutputFrame!;
            SetProjectFrame(frame.Left, frame.Top, frame.Width, frame.Height);
            RefreshMediaPoolUi();
            _selectedClipIndex = _clips.Count == 0 ? -1 : Math.Clamp(snapshot.SelectedIndex, 0, _clips.Count - 1);
            _media = SelectedClip?.Media;
            _position = SelectedClip?.SourceIn ?? 0;
            _inPoint = SelectedClip?.SourceIn ?? 0;
            _outPoint = SelectedClip?.SourceOut ?? 0;
            _audioInPoint = SelectedClip?.AudioIn ?? 0;
            _audioOutPoint = SelectedClip?.AudioOut ?? 0;
            RebuildTimeline();
            if (_selectedClipIndex >= 0) SelectClip(_selectedClipIndex, seekToStart: false);
            else
            {
                SelectedAudioTrackText.Text = "A1 · select a clip";
                LoadVideoColorControls(null);
                ViewerFormat.Text = "ORIGINAL · INTERLACED";
                DurationText.Text = "00:00:00.000";
            }
            Timeline.RestoreView(viewStart, viewDuration);
            Timeline.Position = Math.Clamp(snapshot.Playhead, 0, Timeline.ScrollDuration);
            if (SelectedClip is { } selected)
                _position = Math.Clamp(selected.SourceIn + Timeline.Position - selected.TimelineStart, selected.SourceIn, selected.SourceOut);
            PreviewPlaceholder.IsVisible = _clips.Count == 0;
            PreviewImage.Opacity = _clips.Count == 0 ? 0 : 1;
            PlayButton.IsEnabled = _clips.Count > 0;
            ExportButton.IsEnabled = _clips.Count > 0;
            if (_watermarkSelected && _watermark is not null) SelectWatermarkLayer();
            else SelectVideoLayer();
            RefreshWatermarkPreview();
            RefreshScreenshotsUi();
            UpdateProjectTitle();
            UpdateSelectionUi();
            CurrentTimeText.Text = FormatTime(_position);
            UpdateVu(_position);
            SaveThumbnailPreferences();
            stateApplied = true;
            await ShowCurrentFrameAsync();
            if (FindClipAtTimelinePosition(Timeline.Position) < 0)
                Timeline_OnPositionChanged(Timeline, Timeline.Position);
            ExportStatusText.Text = redo ? "Edit redone" : "Edit undone";
        }
        catch (Exception exception)
        {
            if (!stateApplied)
            {
                if (redo) _editHistory.Undo(); else _editHistory.Redo();
            }
            ExportStatusText.Text = $"Could not restore edit: {exception.Message}";
        }
        finally
        {
            restoredWatermark?.Dispose();
            foreach (var screenshot in restoredScreenshots)
                if (screenshot.Thumbnail is { } image && !reusedImages.Contains(image)) image.Dispose();
            _restoringEditHistory = false;
            IsEnabled = true;
            UpdateHistoryMenu();
        }
    }
}
