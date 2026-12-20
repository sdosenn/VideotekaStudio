using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VideotekaStudio.App.Controls;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

namespace VideotekaStudio.App;

public partial class MainWindow : Window
{
    private sealed record MediaPoolDragPayload(int Index);
    private readonly FfprobeService _probe = new();
    private readonly PreviewPlayer _preview = new();
    private readonly ExportService _export = new();
    private readonly AudioWaveformService _waveformService = new();
    private readonly ThumbnailService _thumbnailService = new();
    private readonly ScreenshotService _screenshotService = new();
    private readonly ProjectFileService _projectFileService = new();
    private readonly List<ProjectClip> _mediaPool = [];
    private readonly List<ProjectClip> _clips = [];
    private readonly List<ProjectScreenshot> _screenshots = [];
    private static readonly DataFormat<MediaPoolDragPayload> MediaPoolIndexFormat =
        DataFormat.CreateInProcessFormat<MediaPoolDragPayload>("VideotekaStudio.MediaPoolIndex");
    private WriteableBitmap _previewBitmap;
    private int _previewWidth = PreviewPlayer.MaxPreviewWidth;
    private int _previewHeight = PreviewPlayer.MaxPreviewHeight;
    private MediaInfo? _media;
    private string? _previewSourcePath;
    private double _playbackTimelineStart;
    private double _playbackSourceStart;
    private double _playbackSegmentEnd;
    private sealed record FrameSeekRequest(MediaInfo Media, double Position, bool QuickPreview, bool HasVideo, Hqdn3dPreset Denoise, string FieldOrder, string? NoiseProfile);
    private readonly LatestRequestWorker<FrameSeekRequest> _frameSeeks;
    private CancellationTokenSource? _exportCancellation;
    private CancellationTokenSource? _waveformCancellation;
    private CancellationTokenSource? _audioSettingsCancellation;
    private CancellationTokenSource? _screenshotCancellation;
    private double _position;
    private double _inPoint;
    private double _outPoint;
    private double _audioInPoint;
    private double _audioOutPoint;
    private float[] _leftLevels = [];
    private float[] _rightLevels = [];
    private int _selectedClipIndex = -1;
    private bool _loadingClipControls;
    private bool _loadingWatermarkControls;
    private bool _watermarkSelected;
    private WatermarkSettings? _watermark;
    private double _projectCropLeft;
    private double _projectCropTop;
    private double _projectCropWidth = 1;
    private double _projectCropHeight = 1;
    private string? _projectPath;
    private string _projectName = "Untitled Project";
    private double _captureInputGainDb = -12;
    private bool _screenshotsBusy;
    private string _thumbnailDividerPath = string.Empty;
    private double _thumbnailDividerScale = 1;
    private double[]? _thumbnailSplits;
    private bool _thumbnailWatermarkEnabled = true;
    private double _thumbnailWatermarkHeightScale = 1;
    private double _thumbnailWatermarkCropLeft;
    private double _thumbnailWatermarkCropRight;
    private double _thumbnailWatermarkCropTop;
    private double _thumbnailWatermarkCropBottom;
    private double _thumbnailWatermarkVerticalOffset;

    private ProjectClip? SelectedClip => _selectedClipIndex >= 0 && _selectedClipIndex < _clips.Count
        ? _clips[_selectedClipIndex]
        : null;

    public MainWindow()
    {
        _frameSeeks = new LatestRequestWorker<FrameSeekRequest>((request, token) =>
            _preview.ShowFrameAsync(request.Media.Path, request.Position, request.Media.Width,
                request.Media.Height, token, request.QuickPreview, request.HasVideo, request.Denoise, request.FieldOrder, request.NoiseProfile));
        _frameSeeks.Failed += exception => Dispatcher.UIThread.Post(() =>
            ExportStatusText.Text = $"Preview error: {exception.Message}");
        InitializeComponent();
        ToolPathsChanged();
        _ = LoadGpusAsync();
        Title = $"Videoteka Studio {App.VersionText}";
        Closed += (_, _) => _audioProfileCancellation?.Cancel();
        _preview.AudioPreparationProgress += value => Dispatcher.UIThread.Post(() =>
        {
            if (_preview.IsPlaying && !_editorBusy) ExportStatusText.Text = value.Status + " · " + value.Detail;
        });
        MediaList.AddHandler(PointerPressedEvent, MediaList_OnPointerPressed,
            Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        Timeline.ScrubCompleted += () =>
        {
            if (FindClipAtTimelinePosition(Timeline.Position) >= 0)
                ScheduleFrameSeek(quickPreview: false);
        };
        UpdateProjectCanvas();

        _previewBitmap = new WriteableBitmap(
            new PixelSize(_previewWidth, _previewHeight),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Opaque);
        PreviewImage.Source = _previewBitmap;

        _preview.FrameReady += Preview_OnFrameReady;
        _preview.PlaybackFinished += Preview_OnPlaybackFinished;
        Timeline.PositionChanged += Timeline_OnPositionChanged;
        Timeline.InPointChanged += (_, value) =>
        {
            var clip = SelectedClip;
            if (clip is null) return;
            SetClipInPoint(clip, value);
        };
        Timeline.OutPointChanged += (_, value) =>
        {
            var clip = SelectedClip;
            if (clip is null) return;
            SetClipOutPoint(clip, value);
        };
        Timeline.AudioInPointChanged += (_, value) =>
        {
            var clip = SelectedClip;
            if (clip is null) return;
            _audioInPoint = Math.Clamp(value, 0, clip.AudioOut - MinimumCutLength());
            clip.AudioIn = _audioInPoint;
            UpdateSelectionUi();
        };
        Timeline.AudioOutPointChanged += (_, value) =>
        {
            var clip = SelectedClip;
            if (clip is null) return;
            _audioOutPoint = Math.Clamp(value, clip.AudioIn + MinimumCutLength(), clip.Media.DurationSeconds);
            clip.AudioOut = _audioOutPoint;
            UpdateSelectionUi();
        };
        Timeline.ZoomChanged += (_, value) => ZoomText.Text = $"Alt + wheel: zoom · {value:0.0}×";
        Timeline.ClipSelected += (_, index) =>
        {
            SelectVideoLayer();
            SelectClip(index, seekToStart: false);
        };
        Timeline.ClipSplitRequested += SplitClip;
        Timeline.EditStarted += () =>
        {
            CancelDenoiseRefresh();
            _frameSeeks.Cancel();
            _preview.Stop();
            SetPlaybackIcon(false);
        };
        Timeline.EditCompleted += () => RefreshTimelinePreview(Timeline.Position, quickPreview: false);
        Timeline.WatermarkLayerSelected += SelectWatermarkLayer;
        Timeline.ClipTrackChanged += clip => { if (ReferenceEquals(clip, SelectedClip)) UpdateAudioTrackText(clip); };
        Timeline.ClipMoved += (clip, timelineStart) =>
        {
            if (!TimelineComposition.Fits(_clips, clip, timelineStart)) return;
            clip.TimelineStart = timelineStart;
            _clips.Sort((left, right) => left.TimelineStart.CompareTo(right.TimelineStart));
            _selectedClipIndex = _clips.IndexOf(clip);
            RebuildTimeline();
        };
        InitializeCensorOverlay();
        FrameOverlay.FrameChanged += (_, frame) =>
        {
            _projectCropLeft = frame.Left;
            _projectCropTop = frame.Top;
            _projectCropWidth = frame.Width;
            _projectCropHeight = frame.Height;
            WatermarkOverlay.SetFrame(frame.Left, frame.Top, frame.Width, frame.Height);
        };
        WatermarkOverlay.WatermarkChanged += (_, watermark) =>
        {
            if (_watermark is null) return;
            _watermark.CenterX = watermark.CenterX;
            _watermark.CenterY = watermark.CenterY;
            _watermark.Width = watermark.Width;
            _loadingWatermarkControls = true;
            WatermarkSizeInput.Value = (decimal)(_watermark.Width * 100);
            _loadingWatermarkControls = false;
            SaveThumbnailPreferences();
        };

        KeyDown += MainWindow_OnKeyDown;
        Closing += (_, _) =>
        {
            SaveExportPreferences();
            CancelDenoiseRefresh();
            SaveThumbnailPreferences();
            _frameSeeks.Dispose();
            _exportCancellation?.Cancel();
            _waveformCancellation?.Cancel();
            _audioSettingsCancellation?.Cancel();
            _screenshotCancellation?.Cancel();
            _preview.Dispose();
        };
        _thumbnailPreferences = _thumbnailPreferencesService.Load();
        ApplyThumbnailPreferences();
        ApplyExportSettings(_exportPreferencesService.Load());
        InitializeEditHistory();
        InitializeTransportShortcuts();
        InitializeRecentProjects();
    }

    private async void OpenButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose video or audio",
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("Video and audio")
                {
                    Patterns = new[] { "*.mov", "*.mkv", "*.mp4", "*.mxf", "*.avi", "*.mts", "*.m2ts" }
                        .Concat(AudioExtensions.Select(extension => "*" + extension)).ToArray()
                },
                new FilePickerFileType("Video")
                {
                    Patterns = ["*.mov", "*.mkv", "*.mp4", "*.mxf", "*.avi", "*.mts", "*.m2ts"]
                },
                new FilePickerFileType("Audio") { Patterns = AudioExtensions.Select(extension => "*" + extension).ToArray() },
                FilePickerFileTypes.All
            ]
        });
        var paths = files.Select(file => file.TryGetLocalPath()).Where(path => !string.IsNullOrWhiteSpace(path)).Cast<string>().ToList();
        if (paths.Count == 0) return;

        SetBusy(true, "Analyzing media…");
        try
        {
            await ImportMediaAsync(paths);
            ExportStatusText.Text = "Ready to export";
        }
        catch (Exception exception)
        {
            ExportStatusText.Text = $"Error: {exception.Message}";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void LiveCaptureButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (!LiveCaptureButton.IsEnabled) return;
        _frameSeeks.Cancel();
        _preview.Stop();
        SetPlaybackIcon(false);
        var captureWindow = new LiveCaptureWindow(_projectPath is null ? null : _captureInputGainDb)
        {
            RecordingSavedAsync = ImportCapturedVideoAsync
        };
        await captureWindow.ShowDialog(this);
        _captureInputGainDb = captureWindow.InputGainDb;
        if (captureWindow.PendingTemporaryPath is { } temporaryPath)
            ExportStatusText.Text = $"Capture kept in temporary file · {temporaryPath}";
    }

    private async Task ImportCapturedVideoAsync(string savedPath)
    {
        SetBusy(true, "Importing captured video…");
        try
        {
            var added = await ImportMediaAsync([savedPath]);
            if (added.Count > 0)
            {
                AddPoolItemToTimeline(added[0], _clips.Count);
                StartupOverlay.IsVisible = false;
                ExportStatusText.Text = $"Captured clip added to timeline · {Path.GetFileName(savedPath)}";
            }
        }
        catch (Exception exception)
        {
            ExportStatusText.Text = $"Capture saved but import failed: {exception.Message}";
            throw;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void StartNewProjectButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ResetProject();
        StartupOverlay.IsVisible = false;
        ExportStatusText.Text = "New project ready";
    }

    private async void StartOpenProjectButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (await OpenProjectFromPickerAsync()) StartupOverlay.IsVisible = false;
    }

    private async void NewProjectButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (!await ConfirmDiscardProjectAsync()) return;
        ResetProject();
        StartupOverlay.IsVisible = false;
        ExportStatusText.Text = "New project ready";
    }

    private async void OpenProjectButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (!await ConfirmDiscardProjectAsync()) return;
        await OpenProjectFromPickerAsync();
    }

    private async void SaveProjectButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        await SaveProjectAsync(saveAs: false);

    private async void SaveProjectAsButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        await SaveProjectAsync(saveAs: true);

    private async void CloseProjectMenuItem_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (!await ConfirmDiscardProjectAsync()) return;
        ResetProject();
        StartupOverlay.IsVisible = true;
        RefreshRecentProjects();
        ExportStatusText.Text = "Project closed";
    }

    private void ImportClipsMenuItem_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (OpenButton.IsEnabled) OpenButton_OnClick(sender, e);
    }

    private void LiveCaptureMenuItem_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (LiveCaptureButton.IsEnabled) LiveCaptureButton_OnClick(sender, e);
    }

    private void ExportVideoMenuItem_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (ExportButton.IsEnabled) ExportButton_OnClick(sender, e);
    }

    // Export tool locations, edited in Options › Preferences and saved with the export preferences.
    private ToolPaths _toolPaths = new(ExportToolPaths.Vspipe, ExportToolPaths.QsvEnc, ExportToolPaths.Plugins);
    private string EncoderFileTag => ExportToolPaths.EncoderFileTag(ExportToolPaths.VendorOf(_toolPaths.Encoder));

    // The encoder in Preferences also drives live capture and the export section's title.
    private void ToolPathsChanged()
    {
        ExportToolPaths.SelectedEncoder = _toolPaths.Encoder;
        if (EncoderSectionText is not null)
            EncoderSectionText.Text = $"{ExportToolPaths.EncoderLabel(ExportToolPaths.VendorOf(_toolPaths.Encoder)).ToUpperInvariant()} · 8-BIT 4:2:0";
    }

    private async void PreferencesMenuItem_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (await new PreferencesWindow(_toolPaths).ShowDialog<ToolPaths?>(this) is not { } paths) return;
        _toolPaths = paths;
        ToolPathsChanged();
        // An encoder picked by path in Preferences moves the export GPU to that vendor's.
        if (GpuCombo.SelectedItem is GpuDevice { Vendor: var vendor } && vendor != ExportToolPaths.VendorOf(paths.Encoder) &&
            (GpuCombo.ItemsSource as IReadOnlyList<GpuDevice>)?.FirstOrDefault(gpu => gpu.Vendor == ExportToolPaths.VendorOf(paths.Encoder)) is { } match)
            GpuCombo.SelectedItem = match;
        SaveExportPreferences();
    }

    private async void AboutMenuItem_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        await new AboutWindow().ShowDialog(this);

    private async void ExitMenuItem_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (await ConfirmDiscardProjectAsync()) Close();
    }

    private async void PlayButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_media is null || _restoringEditHistory || StartupOverlay.IsVisible) return;
        CancelDenoiseRefresh();
        _frameSeeks.Cancel();
        _audioSettingsCancellation?.Cancel();
        if (_preview.IsPlaying)
        {
            _preview.Stop();
            SetPlaybackIcon(false);
            return;
        }

        var segments = TimelineComposition.Build(_clips);
        if (segments.Count == 0) return;
        var timelinePosition = Timeline.Position;
        var segment = segments.FirstOrDefault(part => timelinePosition >= part.Start && timelinePosition < part.End);
        if (segment is null)
        {
            timelinePosition = 0;
            segment = segments[0];
        }
        var anchor = segment.Video ?? segment.Audio ?? segment.Audio2 ?? _clips[0];
        var inspectorIndex = TimelineNavigation.InspectorClipIndex(_clips, _selectedClipIndex, timelinePosition);
        if (inspectorIndex >= 0 && inspectorIndex != _selectedClipIndex) SelectClip(inspectorIndex, seekToStart: false);
        Timeline.Position = timelinePosition;
        var sourcePosition = anchor.SourceIn + timelinePosition - anchor.TimelineStart;
        if (SelectedClip is { } selected)
            _position = Math.Clamp(selected.SourceIn + timelinePosition - selected.TimelineStart, selected.SourceIn, selected.SourceOut);
        _playbackSourceStart = sourcePosition;
        _playbackTimelineStart = timelinePosition;
        _playbackSegmentEnd = segment.End;
        _previewSourcePath = anchor.Media.Path;
        PreviewPlaceholder.IsVisible = false;
        PreviewImage.Opacity = 1;
        FrameOverlay.IsVisible = !_fullscreenPreview && segment.Video is not null;
        RefreshWatermarkPreview();
        SetPlaybackIcon(true);
        try
        {
            var audio = new[] { PreviewAudioAt(segment.Audio, timelinePosition), PreviewAudioAt(segment.Audio2, timelinePosition) }
                .OfType<PreviewAudio>().ToArray();
            await _preview.PlayAsync(anchor.Media.Path, sourcePosition, sourcePosition + segment.End - timelinePosition,
                anchor.Media.FramesPerSecond, anchor.Media.Width, anchor.Media.Height, audio,
                hasVideo: segment.Video is not null, denoise: segment.Video?.Denoise ?? Hqdn3dPreset.Off,
                fieldOrder: anchor.Media.FieldOrder);
        }
        catch (Exception exception)
        {
            SetPlaybackIcon(false);
            ExportStatusText.Text = $"Preview error: {exception.Message}";
        }
    }

    private async void StopButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try { await StopAndReturnToStartAsync(); }
        catch (Exception exception) { ExportStatusText.Text = $"Preview error: {exception.Message}"; }
    }

    private void SetPlaybackIcon(bool playing)
    {
        PlayIcon.IsVisible = !playing;
        PauseIcon.IsVisible = playing;
    }

    private async void JumpInButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => await SeekToAsync(_inPoint);
    private async void JumpOutButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => await SeekToAsync(_outPoint);

    private void MarkInButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var clip = SelectedClip;
        if (clip is null) return;
        SetClipInPoint(clip, _position);
    }

    private void MarkOutButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var clip = SelectedClip;
        if (clip is null) return;
        SetClipOutPoint(clip, _position);
    }

    private void ClearInButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var clip = SelectedClip;
        if (clip is null) return;
        SetClipInPoint(clip, 0);
    }

    private void ClearOutButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var clip = SelectedClip;
        if (clip is null) return;
        SetClipOutPoint(clip, clip.Media.DurationSeconds);
    }

    private (double PreviousEnd, double NextStart) GetClipNeighborBounds(ProjectClip clip) =>
        TimelineComposition.NeighborBounds(_clips, clip);

    private void SetClipInPoint(ProjectClip clip, double requestedSourceIn)
    {
        var (previousEnd, _) = GetClipNeighborBounds(clip);
        var latestSourceIn = clip.SourceOut - MinimumDuration(clip.Media);
        var earliestSourceIn = Math.Min(latestSourceIn,
            Math.Max(0, clip.SourceIn + previousEnd - clip.TimelineStart));
        _inPoint = Math.Clamp(requestedSourceIn, earliestSourceIn, latestSourceIn);
        clip.TimelineStart += _inPoint - clip.SourceIn;
        clip.SourceIn = _inPoint;
        if (clip.AudioLinked) clip.AudioIn = _audioInPoint = _inPoint;
        RebuildTimeline();
        UpdateSelectionUi();
    }

    private void SetClipOutPoint(ProjectClip clip, double requestedSourceOut)
    {
        var (_, nextStart) = GetClipNeighborBounds(clip);
        var earliestSourceOut = clip.SourceIn + MinimumDuration(clip.Media);
        var latestSourceOut = Math.Max(earliestSourceOut,
            Math.Min(clip.Media.DurationSeconds, clip.SourceIn + nextStart - clip.TimelineStart));
        _outPoint = Math.Clamp(requestedSourceOut, earliestSourceOut, latestSourceOut);
        clip.SourceOut = _outPoint;
        if (clip.AudioLinked) clip.AudioOut = _audioOutPoint = _outPoint;
        RebuildTimeline();
        UpdateSelectionUi();
    }

    private async Task<bool> OpenProjectFromPickerAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open Videoteka Studio project",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Videoteka Studio project") { Patterns = ["*.vtsp", "*.srop"] },
                FilePickerFileTypes.All
            ]
        });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path)) return false;

        return await OpenProjectAsync(path);
    }

    private async Task<bool> OpenProjectAsync(string path)
    {
        SetBusy(true, "Loading project…");
        try
        {
            var project = await _projectFileService.LoadAsync(path);
            await RestoreProjectAsync(project, path);
            ResetEditHistory();
            StartupOverlay.IsVisible = false;
            RememberProject(path, project.Screenshots.Count > 0);
            return true;
        }
        catch (Exception exception)
        {
            ExportStatusText.Text = $"Project load error: {exception.Message}";
            StartupRecentStatusText.Text = $"Could not open project: {exception.Message}";
            return false;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task SaveProjectAsync(bool saveAs)
    {
        var path = saveAs ? null : _projectPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            var destination = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save Videoteka Studio project",
                SuggestedFileName = $"{SanitizeFileName(_projectName)}.vtsp",
                DefaultExtension = "vtsp",
                FileTypeChoices = [new FilePickerFileType("Videoteka Studio project") { Patterns = ["*.vtsp"] }]
            });
            path = destination?.TryGetLocalPath();
        }
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            _projectPath = path;
            _projectName = Path.GetFileNameWithoutExtension(path);
            await _projectFileService.SaveAsync(path, CreateProjectDocument());
            SaveExportPreferences();
            UpdateProjectTitle();
            ExportStatusText.Text = $"Project saved · {Path.GetFileName(path)}";
            RememberProject(path, _screenshots.Count > 0);
        }
        catch (Exception exception)
        {
            ExportStatusText.Text = $"Project save error: {exception.Message}";
        }
    }

    private ProjectDocument CreateProjectDocument() => new()
    {
        Name = _projectName,
        MediaPoolPaths = _mediaPool.Select(clip => clip.Media.Path).Distinct(StringComparer.Ordinal).ToList(),
        TimelineClips = _clips.Select(clip => new ProjectClipState
        {
            Id = clip.Id,
            SourcePath = clip.Media.Path,
            TimelineStart = clip.TimelineStart,
            SourceIn = clip.SourceIn,
            SourceOut = clip.SourceOut,
            AudioIn = clip.AudioIn,
            AudioOut = clip.AudioOut,
            HasVideo = clip.HasVideo,
            HasAudio = clip.HasAudio,
            AudioLinked = clip.AudioLinked,
            AudioTrack = clip.AudioTrack,
            AudioShiftMilliseconds = clip.AudioShiftMilliseconds,
            Denoise = clip.Denoise,
            NoiseProfile = clip.NoiseProfile,
            Brightness = clip.Brightness,
            Contrast = clip.Contrast,
            Saturation = clip.Saturation,
            Intro = clip.Intro,
            IntroDuration = clip.IntroDuration,
            Censors = clip.Censors.Count > 0 ? Censors.Clone(clip.Censors) : null,
            AudioGainDb = clip.AudioGainDb,
            AudioDenoise = clip.AudioDenoise,
        }).ToList(),
        NoiseProfiles = _clips.Where(clip => clip.Denoise == Hqdn3dPreset.NoiseProfile)
            .Select(clip => clip.NoiseProfile).OfType<string>().Distinct()
            .Select(id => (Id: id, Text: NoiseProfileService.Load(id))).Where(item => item.Text is not null)
            .ToDictionary(item => item.Id, item => item.Text!) is { Count: > 0 } profiles ? profiles : null,
        SelectedClipIndex = _selectedClipIndex,
        PlayheadPosition = Timeline.Position,
        TimelineViewStart = Timeline.ViewStart,
        TimelineViewDuration = Timeline.VisibleDuration,
        ExportSettings = ReadExportSettings(),
        CaptureInputGainDb = _captureInputGainDb,
        MuteA1 = _mutedAudioTracks[0],
        MuteA2 = _mutedAudioTracks[1],
        Watermark = _watermark is null ? null : new WatermarkSettings
        {
            ImagePath = _watermark.ImagePath,
            CenterX = _watermark.CenterX,
            CenterY = _watermark.CenterY,
            Width = _watermark.Width,
            RotationDegrees = _watermark.RotationDegrees,
            PixelWidth = _watermark.PixelWidth,
            PixelHeight = _watermark.PixelHeight
        },
        OutputFrame = new ProjectFrameSettings
        {
            Left = _projectCropLeft,
            Top = _projectCropTop,
            Width = _projectCropWidth,
            Height = _projectCropHeight
        },
        Screenshots = _screenshots.Select(screenshot => new ProjectScreenshot
        {
            SourcePath = screenshot.SourcePath,
            PositionSeconds = screenshot.PositionSeconds,
            OffsetX = screenshot.OffsetX,
            OffsetY = screenshot.OffsetY,
            Zoom = screenshot.Zoom,
            ClipId = ScreenshotProcessing.Resolve(screenshot, _clips)?.Id ?? screenshot.ClipId,
            Processing = CurrentScreenshotSettings(screenshot)
        }).ToList(),
        ThumbnailDividerPath = _thumbnailDividerPath,
        ThumbnailDividerScale = _thumbnailDividerScale,
        ThumbnailSplits = _thumbnailSplits,
        ThumbnailWatermarkEnabled = _thumbnailWatermarkEnabled,
        ThumbnailWatermarkHeightScale = _thumbnailWatermarkHeightScale,
        ThumbnailWatermarkCropLeft = _thumbnailWatermarkCropLeft,
        ThumbnailWatermarkCropRight = _thumbnailWatermarkCropRight,
        ThumbnailWatermarkCropTop = _thumbnailWatermarkCropTop,
        ThumbnailWatermarkCropBottom = _thumbnailWatermarkCropBottom,
        ThumbnailWatermarkVerticalOffset = _thumbnailWatermarkVerticalOffset
    };

    private async Task RestoreProjectAsync(ProjectDocument project, string path)
    {
        ResetProject(resetExportSettings: false);
        _projectPath = path;
        _projectName = string.IsNullOrWhiteSpace(project.Name)
            ? Path.GetFileNameWithoutExtension(path)
            : project.Name;
        ApplyExportSettings(project.ExportSettings);
        foreach (var text in project.NoiseProfiles?.Values ?? Enumerable.Empty<string>()) NoiseProfileService.Store(text);
        _captureInputGainDb = LiveCaptureSession.ClampInputGain(project.CaptureInputGainDb);
        SetAudioTrackMutes(project.MuteA1, project.MuteA2);

        var allPaths = project.MediaPoolPaths
            .Concat(project.TimelineClips.Select(clip => clip.SourcePath))
            .Where(sourcePath => !string.IsNullOrWhiteSpace(sourcePath))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var availablePaths = allPaths.Where(File.Exists).ToList();
        var missingCount = allPaths.Count - availablePaths.Count;
        await ImportMediaAsync(availablePaths);
        var assetsByPath = _mediaPool.ToDictionary(clip => clip.Media.Path, StringComparer.Ordinal);

        foreach (var state in project.TimelineClips)
        {
            if (!assetsByPath.TryGetValue(state.SourcePath, out var asset)) continue;
            var mediaDuration = asset.Media.DurationSeconds;
            var sourceIn = Math.Clamp(state.SourceIn, 0, Math.Max(0, mediaDuration - MinimumDuration(asset.Media)));
            var sourceOut = Math.Clamp(state.SourceOut, sourceIn + MinimumDuration(asset.Media), mediaDuration);
            var clip = new ProjectClip(asset.Media)
            {
                Id = state.Id == Guid.Empty ? Guid.NewGuid() : state.Id,
                Thumbnail = asset.Thumbnail,
                AudioAnalysis = asset.AudioAnalysis,
                TimelineStart = Math.Max(0, state.TimelineStart),
                SourceIn = sourceIn,
                SourceOut = sourceOut,
                AudioIn = Math.Clamp(state.AudioIn, 0, mediaDuration),
                AudioOut = Math.Clamp(state.AudioOut, 0, mediaDuration),
                HasVideo = state.HasVideo && asset.Media.HasVideoStream,
                HasAudio = state.HasAudio,
                AudioLinked = state.AudioLinked,
                AudioTrack = state.AudioTrack,
                AudioShiftMilliseconds = Math.Clamp(state.AudioShiftMilliseconds, -5000, 5000),
                Denoise = Hqdn3dService.Normalize(state.Denoise),
                NoiseProfile = state.NoiseProfile,
                Brightness = VideoColorAdjustment.ClampBrightness(state.Brightness),
                Contrast = VideoColorAdjustment.ClampContrast(state.Contrast),
                Saturation = VideoColorAdjustment.ClampSaturation(state.Saturation),
                Intro = IntroEffects.Normalize(state.Intro),
                IntroDuration = IntroEffects.ClampDuration(state.IntroDuration),
                Censors = state.Censors?.Select(Censors.Normalize).ToList() ?? [],
                AudioGainDb = Math.Clamp(state.AudioGainDb, -24, 24),
                AudioDenoise = state.AudioDenoise ?? new()
            };
            if (clip.AudioOut <= clip.AudioIn) clip.AudioOut = Math.Min(mediaDuration, clip.AudioIn + MinimumDuration(asset.Media));
            _clips.Add(clip);
        }

        _clips.Sort((left, right) => left.TimelineStart.CompareTo(right.TimelineStart));
        var legacyFrame = project.TimelineClips.Count == 0
            ? null
            : project.TimelineClips[Math.Clamp(project.SelectedClipIndex, 0, project.TimelineClips.Count - 1)];
        SetProjectFrame(
            project.OutputFrame?.Left ?? legacyFrame?.CropLeft ?? 0,
            project.OutputFrame?.Top ?? legacyFrame?.CropTop ?? 0,
            project.OutputFrame?.Width ?? legacyFrame?.CropWidth ?? 1,
            project.OutputFrame?.Height ?? legacyFrame?.CropHeight ?? 1);
        if (_thumbnailPreferences is null && project.Watermark is { } savedWatermark)
        {
            if (File.Exists(savedWatermark.ImagePath))
            {
                var image = new Bitmap(savedWatermark.ImagePath);
                savedWatermark.Image = image;
                savedWatermark.PixelWidth = image.PixelSize.Width;
                savedWatermark.PixelHeight = image.PixelSize.Height;
                savedWatermark.CenterX = Math.Clamp(savedWatermark.CenterX, -1, 2);
                savedWatermark.CenterY = Math.Clamp(savedWatermark.CenterY, -1, 2);
                savedWatermark.Width = Math.Clamp(savedWatermark.Width, 0.02, 2);
                _watermark = savedWatermark;
            }
            else
            {
                missingCount++;
            }
        }
        foreach (var savedScreenshot in project.Screenshots.Take(3))
        {
            if (!File.Exists(savedScreenshot.SourcePath))
            {
                missingCount++;
                continue;
            }
            var screenshot = new ProjectScreenshot
            {
                SourcePath = savedScreenshot.SourcePath,
                PositionSeconds = Math.Max(0, savedScreenshot.PositionSeconds),
                OffsetX = Math.Clamp(savedScreenshot.OffsetX, -1, 1),
                OffsetY = Math.Clamp(savedScreenshot.OffsetY, -1, 1),
                Zoom = Math.Clamp(savedScreenshot.Zoom, 0.1, 3),
                ClipId = savedScreenshot.ClipId,
                Processing = savedScreenshot.Processing
            };
            try
            {
                UpdateScreenshotProcessing(screenshot);
                screenshot.Thumbnail = await _screenshotService.CreateThumbnailAsync(screenshot);
                _screenshots.Add(screenshot);
            }
            catch
            {
                missingCount++;
            }
        }
        _thumbnailSplits = project.ThumbnailSplits;
        if (_thumbnailPreferences is null)
        {
            _thumbnailDividerPath = File.Exists(project.ThumbnailDividerPath)
                ? project.ThumbnailDividerPath
                : string.Empty;
            if (!string.IsNullOrWhiteSpace(project.ThumbnailDividerPath) && string.IsNullOrWhiteSpace(_thumbnailDividerPath))
                missingCount++;
            _thumbnailDividerScale = project.Version <= 5
                ? 1
                : Math.Clamp(project.ThumbnailDividerScale, 0.5, 1.5);
            _thumbnailWatermarkEnabled = project.ThumbnailWatermarkEnabled;
            _thumbnailWatermarkHeightScale = Math.Clamp(project.ThumbnailWatermarkHeightScale, 0.5, 1.5);
            _thumbnailWatermarkCropLeft = Math.Clamp(project.ThumbnailWatermarkCropLeft, 0, 0.45);
            _thumbnailWatermarkCropRight = Math.Clamp(project.ThumbnailWatermarkCropRight, 0, 0.45);
            _thumbnailWatermarkCropTop = Math.Clamp(project.ThumbnailWatermarkCropTop, 0, 0.45);
            _thumbnailWatermarkCropBottom = Math.Clamp(project.ThumbnailWatermarkCropBottom, 0, 0.45);
            _thumbnailWatermarkVerticalOffset = Math.Clamp(project.ThumbnailWatermarkVerticalOffset, -0.5, 0.5);
            SaveThumbnailPreferences();
        }
        RefreshMediaPoolUi();
        RefreshScreenshotsUi();
        if (_clips.Count > 0)
        {
            PreviewPlaceholder.IsVisible = false;
            PreviewImage.Opacity = 1;
            PlayButton.IsEnabled = true;
            ExportButton.IsEnabled = true;
            var selectedIndex = Math.Clamp(project.SelectedClipIndex, 0, _clips.Count - 1);
            SelectClip(selectedIndex, seekToStart: false);
            Timeline.RestoreView(project.TimelineViewStart, project.TimelineViewDuration);
            Timeline.Position = Math.Clamp(project.PlayheadPosition, 0, Timeline.ScrollDuration);
            var selected = SelectedClip!;
            _position = Math.Clamp(selected.SourceIn + Timeline.Position - selected.TimelineStart,
                selected.SourceIn, selected.SourceOut);
            CurrentTimeText.Text = FormatTime(_position);
            await ShowCurrentFrameAsync();
            RefreshWatermarkPreview();
            if (FindClipAtTimelinePosition(Timeline.Position) < 0)
                Timeline_OnPositionChanged(Timeline, Timeline.Position);
        }
        else
        {
            RebuildTimeline();
        }
        UpdateProjectTitle();
        ExportStatusText.Text = missingCount == 0
            ? $"Project loaded · {Path.GetFileName(path)}"
            : $"Project loaded with {missingCount} missing media file(s)";
    }

    private void ResetProject(bool resetExportSettings = true)
    {
        SaveExportPreferences();
        CancelDenoiseRefresh();
        SetFullscreenPreview(false);
        _historyReady = false;
        _preview.Stop();
        SetPlaybackIcon(false);
        _frameSeeks.Cancel();
        _waveformCancellation?.Cancel();
        _waveformCancellation?.Dispose();
        _waveformCancellation = null;
        _mediaPool.Clear();
        _clips.Clear();
        foreach (var screenshot in _screenshots) screenshot.Thumbnail?.Dispose();
        _screenshots.Clear();
        _media = null;
        _selectedClipIndex = -1;
        _position = 0;
        _inPoint = 0;
        _outPoint = 0;
        _audioInPoint = 0;
        _audioOutPoint = 0;
        _projectPath = null;
        _projectName = "Untitled Project";
        _captureInputGainDb = -12;
        SetAudioTrackMutes(false, false);
        ReleaseWatermarkImage();
        _watermark = null;
        _watermarkSelected = false;
        _thumbnailDividerPath = string.Empty;
        _thumbnailDividerScale = 1;
        _thumbnailSplits = null;
        _thumbnailWatermarkEnabled = true;
        _thumbnailWatermarkHeightScale = 1;
        _thumbnailWatermarkCropLeft = 0;
        _thumbnailWatermarkCropRight = 0;
        _thumbnailWatermarkCropTop = 0;
        _thumbnailWatermarkCropBottom = 0;
        _thumbnailWatermarkVerticalOffset = 0;
        SetProjectFrame(0, 0, 1, 1);
        RefreshMediaPoolUi();
        RefreshScreenshotsUi();
        Timeline.Clips = [];
        Timeline.SelectedClipIndex = -1;
        Timeline.Position = 0;
        Timeline.SetProjectDuration(0.04, fitTimeline: true);
        Timeline.RestoreView(0, 0.04);
        Timeline.ActiveTool = TimelineTool.Select;
        SelectToolButton.IsChecked = true;
        BladeToolButton.IsChecked = false;
        TimelineEmptyHint.IsVisible = true;
        PreviewPlaceholder.IsVisible = true;
        PreviewImage.Opacity = 0;
        FrameOverlay.IsVisible = false;
        FrameOverlay.IsHitTestVisible = true;
        WatermarkOverlay.IsVisible = false;
        WatermarkOverlay.IsHitTestVisible = false;
        WatermarkInspectorPanel.IsVisible = false;
        PlayButton.IsEnabled = false;
        ExportButton.IsEnabled = false;
        AudioLinkButton.IsEnabled = false;
        SelectedAudioTrackText.Text = "A1 · select a clip";
        LoadVideoColorControls(null);
        ViewerFormat.Text = "ORIGINAL · INTERLACED";
        CurrentTimeText.Text = "00:00:00.000";
        DurationText.Text = "00:00:00.000";
        InOutText.Text = "IN 00:00:00.000     OUT 00:00:00.000";
        SelectionDurationText.Text = "Selection: 00:00:00.000";
        SetVu(0, 0);
        if (resetExportSettings) ApplyExportSettings(_exportPreferencesService.Load());
        ApplyThumbnailPreferences();
        UpdateProjectTitle();
        ResetEditHistory();
    }

    private async Task<bool> ConfirmDiscardProjectAsync()
    {
        if (_mediaPool.Count == 0 && _clips.Count == 0 && _screenshots.Count == 0 && _projectPath is null) return true;
        var result = false;
        var dialog = new Window
        {
            Title = "Close current project?",
            Width = 440,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var keepButton = new Button { Content = "Keep Current Project", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
        var discardButton = new Button { Content = "Discard and Continue", Classes = { "accent" } };
        keepButton.Click += (_, _) => dialog.Close(false);
        discardButton.Click += (_, _) => dialog.Close(true);
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(24),
            Spacing = 20,
            Children =
            {
                new TextBlock
                {
                    Text = "Unsaved changes may be lost. Save the current project before continuing if you want to keep them.",
                    TextWrapping = TextWrapping.Wrap
                },
                new StackPanel
                {
                    Orientation = Avalonia.Layout.Orientation.Horizontal,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { keepButton, discardButton }
                }
            }
        };
        result = await dialog.ShowDialog<bool>(this);
        return result;
    }

    private void ApplyExportSettings(ExportSettings settings)
    {
        DeinterlaceToggle.IsChecked = settings.EnableDeinterlace;
        ExportWatermarkToggle.IsChecked = settings.EnableWatermark;
        for (var index = 0; index < PresetCombo.ItemCount; index++)
        {
            if (PresetCombo.Items[index] is ComboBoxItem item &&
                string.Equals(item.Content?.ToString(), settings.QtgmcPreset, StringComparison.OrdinalIgnoreCase))
            {
                PresetCombo.SelectedIndex = index;
                break;
            }
        }
        SourceMatchInput.Value = settings.SourceMatch;
        QtgmcSharpnessInput.Value = (decimal)settings.QtgmcSharpness;
        QtgmcGpuToggle.IsChecked = settings.EnableQtgmcGpu;
        _savedGpuName = settings.GpuName;
        _savedQtgmcGpuIndex = Math.Clamp(settings.QtgmcGpuDeviceIndex, 0, 15);
        WidthInput.Value = settings.OutputWidth;
        HeightInput.Value = settings.OutputHeight;
        FineSharpToggle.IsChecked = settings.EnableFineSharp;
        FineSharpInput.Value = (decimal)settings.FineSharpStrength;
        FineSharpCstrInput.Value = (decimal)settings.FineSharpEqualization;
        FineSharpBeforeUpscaleToggle.IsChecked = settings.FineSharpBeforeUpscale;
        VideoCodecCombo.SelectedIndex = string.Equals(settings.VideoCodec, "av1", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        CqpQualityInput.Value = settings.EffectiveCqpQuality;
        _toolPaths = new ToolPaths(
            File.Exists(settings.VspipePath) && settings.VspipePath != ExportToolPaths.SystemVspipe ? settings.VspipePath : ExportToolPaths.Vspipe,
            File.Exists(settings.QsvEncPath) ? settings.QsvEncPath : ExportToolPaths.QsvEnc,
            Directory.Exists(settings.ExtraPluginPath) ? settings.ExtraPluginPath : ExportToolPaths.Plugins);
        ToolPathsChanged();
        SelectSavedGpu();
    }

    private void VideoCodecCombo_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (CqpQualityInput is null || CodecQpHint is null) return;
        var isAv1 = VideoCodecCombo.SelectedIndex == 1;
        var previousQp = DecimalToInt(CqpQualityInput.Value, 23);
        var useHevcDefault = isAv1 && previousQp == 23;
        var useAv1Default = !isAv1 && previousQp == 96;
        var maximum = isAv1 ? 255 : 51;
        CqpQualityInput.Maximum = maximum;
        if (useHevcDefault) CqpQualityInput.Value = 96;
        else if (useAv1Default) CqpQualityInput.Value = 23;
        CodecQpHint.Text = isAv1
            ? "AV1 CQP uses 0–255. Lower QP means higher quality and a larger file."
            : "HEVC CQP uses 0–51. Lower QP means higher quality and a larger file.";
    }

    private void RefreshMediaPoolUi()
    {
        MediaList.ItemsSource = null;
        MediaList.ItemsSource = _mediaPool;
        EmptyMediaHint.IsVisible = _mediaPool.Count == 0;
        MediaList.IsVisible = _mediaPool.Count > 0;
    }

    private void RefreshScreenshotsUi()
    {
        ScheduleEditCheckpoint();
        if (_historyReady) UpdateHistoryMenu();
        var selectedIndex = ScreenshotList.SelectedIndex;
        for (var index = 0; index < _screenshots.Count; index++) _screenshots[index].SlotNumber = index + 1;
        ScreenshotList.ItemsSource = null;
        ScreenshotList.ItemsSource = _screenshots;
        ScreenshotList.IsVisible = _screenshots.Count > 0;
        EmptyScreenshotHint.IsVisible = _screenshots.Count == 0;
        ScreenshotCountText.Text = $"{_screenshots.Count} / 3";
        ScreenshotList.SelectedIndex = _screenshots.Count == 0
            ? -1
            : Math.Clamp(selectedIndex, 0, _screenshots.Count - 1);
        CaptureScreenshotButton.IsEnabled = !_screenshotsBusy && TimelineComposition.At(_clips, Timeline.Position, true) is not null && _screenshots.Count < 3;
        DeleteScreenshotButton.IsEnabled = !_screenshotsBusy && ScreenshotList.SelectedIndex >= 0;
        ExportScreenshotsButton.IsEnabled = !_screenshotsBusy && _screenshots.Count > 0;
    }

    private void UpdateProjectTitle() =>
        ProjectTitle.Text = $"{_projectName} · {_clips.Count} clips · {_mediaPool.Count} media · {_screenshots.Count} stills";

    private static string SanitizeFileName(string name)
    {
        foreach (var invalidCharacter in Path.GetInvalidFileNameChars()) name = name.Replace(invalidCharacter, '_');
        return string.IsNullOrWhiteSpace(name) ? "Untitled Project" : name;
    }

    private static double MinimumDuration(MediaInfo media) => 1 / Math.Max(1, media.FramesPerSecond);

    private async void ExportButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => await ExportVideoAsync(false);

    private void UpdateExportTestButton()
    {
        if (ExportTestButton is not null)
            ExportTestButton.IsEnabled = !_editorBusy && _clips.Count > 0 && _exportCancellation is null;
    }

    private async void ExportTest_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => await ExportVideoAsync(true);

    private async Task ExportVideoAsync(bool test)
    {
        if (_media is null || _editorBusy || _exportCancellation is not null) return;
        var testStart = Timeline.Position;
        if (test && testStart >= _clips.Max(clip => clip.TimelineStart + clip.Duration))
        {
            ExportStatusText.Text = "Move the playhead inside the timeline to export a test.";
            return;
        }
        if (_clips.Any(clip => clip.HasAudio && clip.AudioDenoise is { Enabled: true, Method: AudioDenoiseMethod.UvrDenoiseDebleed }) &&
            !UvrDenoiseService.IsInstalled && !await new UvrDownloadWindow().ShowDialog<bool>(this))
        {
            ExportStatusText.Text = "Export canceled · UVR Denoise-Debleed is not installed.";
            return;
        }
        var destination = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = test ? "Save 10-second upscale test" : "Save rendered video",
            SuggestedFileName = test ? $"{SanitizeFileName(_projectName)}-upscale-test.mkv" : _clips.Count > 1
                ? $"Timeline_1_{(VideoCodecCombo.SelectedIndex == 1 ? "AV1" : "HEVC")}_{EncoderFileTag}.mkv"
                : $"{Path.GetFileNameWithoutExtension(_media.FileName)}_cut_{(VideoCodecCombo.SelectedIndex == 1 ? "av1" : "hevc")}_{EncoderFileTag.ToLowerInvariant()}.mkv",
            DefaultExtension = "mkv",
            FileTypeChoices = [new FilePickerFileType("Matroska video") { Patterns = ["*.mkv"] }]
        });
        var outputPath = destination?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(outputPath)) return;

        _exportCancellation = new CancellationTokenSource();
        SaveExportPreferences();
        SetExporting(true);
        var exportClock = System.Diagnostics.Stopwatch.StartNew();
        var finished = false;
        var elapsedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        elapsedTimer.Tick += (_, _) => ExportElapsedText.Text = $"Export elapsed {ExportProgressMonitor.Time(exportClock.Elapsed.TotalSeconds)} · ETA refers to current stage";
        ExportElapsedText.Text = "Export elapsed 00:00 · ETA refers to current stage";
        elapsedTimer.Start();
        try
        {
            var progress = new Progress<ExportProgress>(value =>
            {
                if (finished) return;
                ExportProgressBar.Value = value.Percent;
                ExportProgressBar.IsIndeterminate = value.IsIndeterminate;
                ExportStatusText.Text = string.IsNullOrWhiteSpace(value.Detail)
                    ? value.Status
                    : $"{value.Status} · {value.Detail}";
            });
            await MeasureMissingNoiseProfilesAsync(_exportCancellation.Token);
            await _export.ExportSequenceAsync(_clips, outputPath, ReadExportSettings(), _watermark, progress, _exportCancellation.Token,
                rangeStart: test ? testStart : null, rangeDuration: test ? 10 : null, mutedAudioTracks: _mutedAudioTracks.ToArray());
            ExportProgressBar.Value = 100;
            ExportStatusText.Text = $"Complete · {Path.GetFileName(outputPath)}";
        }
        catch (OperationCanceledException)
        {
            ExportStatusText.Text = ExportService.HasResumableParts(outputPath)
                ? "Export canceled · finished parts are kept: export to the same file again to continue."
                : "Export canceled";
        }
        catch (Exception exception)
        {
            var logPath = ExportDiagnostics.SaveFailure(exception);
            ExportStatusText.Text = $"Export error: {exception.Message}" +
                (logPath is null ? string.Empty : $"\nFull log: {logPath}");
        }
        finally
        {
            finished = true;
            elapsedTimer.Stop();
            ExportElapsedText.Text = $"Export elapsed {ExportProgressMonitor.Time(exportClock.Elapsed.TotalSeconds)}";
            ExportProgressBar.IsIndeterminate = false;
            _exportCancellation.Dispose();
            _exportCancellation = null;
            SetExporting(false);
        }
    }

    private void CancelExportButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => _exportCancellation?.Cancel();

    private async void CopyExportSettingsButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            ExportStatusText.Text = "Clipboard is unavailable";
            return;
        }

        try
        {
            await clipboard.SetValueAsync(DataFormat.Text, BuildExportSettingsDescription(ReadExportSettings()));
            ExportStatusText.Text = "Export settings copied to clipboard";
        }
        catch (Exception exception)
        {
            ExportStatusText.Text = $"Could not copy export settings: {exception.Message}";
        }
    }

    private string BuildExportSettingsDescription(ExportSettings settings) =>
        ExportSettingsDescription.Build(settings, _clips, _watermark);

    private void AudioLinkButton_OnChanged(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_loadingClipControls) return;
        var clip = SelectedClip;
        if (clip is null) return;
        var linked = AudioLinkButton.IsChecked == true;
        if (!clip.HasVideo || !clip.HasAudio) return;
        clip.AudioLinked = linked;
        if (linked)
        {
            Timeline.LinkAudioToVideo();
            clip.AudioIn = clip.SourceIn;
            clip.AudioOut = clip.SourceOut;
            _audioInPoint = clip.AudioIn;
            _audioOutPoint = clip.AudioOut;
            AudioLinkButton.Content = "🔗 A1 linked";
        }
        else
        {
            Timeline.AudioLinked = false;
            AudioLinkButton.Content = "⛓ A1 unlinked";
        }
        UpdateSelectionUi();
    }

    private void Timeline_OnPositionChanged(object? sender, double position) => RefreshTimelinePreview(position);

    private void RefreshTimelinePreview(double position, bool quickPreview = true)
    {
        CancelDenoiseRefresh();
        var index = FindClipAtTimelinePosition(position);
        if (index < 0)
        {
            _frameSeeks.Cancel();
            _preview.Stop();
            SetPlaybackIcon(false);
            PreviewImage.Opacity = 0;
            PreviewPlaceholder.IsVisible = false;
            FrameOverlay.IsVisible = false;
            WatermarkOverlay.IsVisible = false;
            CurrentTimeText.Text = FormatTime(position);
            SetVu(0, 0);
            return;
        }
        var inspectorIndex = TimelineNavigation.InspectorClipIndex(_clips, _selectedClipIndex, position);
        if (inspectorIndex != _selectedClipIndex) SelectClip(inspectorIndex, seekToStart: false);
        var clip = SelectedClip!;
        PreviewImage.Opacity = 1;
        FrameOverlay.IsVisible = !_fullscreenPreview && TimelineComposition.At(_clips, Timeline.Position, true) is not null;
        RefreshWatermarkPreview();
        _position = Math.Clamp(clip.SourceIn + position - clip.TimelineStart, clip.SourceIn, clip.SourceOut);
        CurrentTimeText.Text = FormatTime(_position);
        ScheduleFrameSeek(quickPreview);
        UpdateVu(_position);
    }

    private void Preview_OnFrameReady(object? sender, PreviewFrameEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (e.Generation != _preview.Generation || e.SourcePath != _previewSourcePath) return;
            if (!e.IsStillFrame)
            {
                Timeline.Position = _playbackTimelineStart + e.PositionSeconds - _playbackSourceStart;
                var clip = SelectedClip;
                _position = clip is null ? e.PositionSeconds : Math.Clamp(
                    clip.SourceIn + Timeline.Position - clip.TimelineStart, clip.SourceIn, clip.SourceOut);
                CurrentTimeText.Text = FormatTime(_position);
            }
            _lastPreviewFrame = e;
            PaintPreviewFrame(e);
            UpdateVu(_position);
        });
    }

    private void Preview_OnPlaybackFinished(object? sender, PlaybackFinishedEventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (e.Generation != _preview.Generation) return;
            SetPlaybackIcon(false);
            SetVu(0, 0);
            if (e.CompletedNormally)
            {
                Timeline.Position = _playbackSegmentEnd;
                if (_playbackSegmentEnd < _clips.Max(clip => clip.TimelineStart + clip.Duration) - 0.000001)
                    PlayButton_OnClick(null, new Avalonia.Interactivity.RoutedEventArgs());
            }
        });

    private void AudioGainSlider_OnValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        ScheduleEditCheckpoint();
        AudioGainText.Text = $"{e.NewValue:+0.0;-0.0;0.0} dB";
        if (!_loadingClipControls && SelectedClip is { } clip) clip.AudioGainDb = e.NewValue;
        UpdateVu(_position);
        SchedulePlaybackRestartForAudioChange();
    }

    private void AudioShiftInput_OnValueChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        ScheduleEditCheckpoint();
        if (!_loadingClipControls && SelectedClip is { } clip)
        {
            clip.AudioShiftMilliseconds = DecimalToInt(e.NewValue, 0);
            Timeline.InvalidateVisual();
        }
        UpdateVu(_position);
        SchedulePlaybackRestartForAudioChange();
    }

    private void SelectToolButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        Timeline.ActiveTool = TimelineTool.Select;
        SelectToolButton.IsChecked = true;
        BladeToolButton.IsChecked = false;
        ExportStatusText.Text = "Select tool active";
    }

    private void BladeToolButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        Timeline.ActiveTool = TimelineTool.Blade;
        SelectToolButton.IsChecked = false;
        BladeToolButton.IsChecked = true;
        ExportStatusText.Text = "Blade tool active · click a V1 clip to split";
    }

    private void SnappingButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        Timeline.SnappingEnabled = SnappingButton.IsChecked == true;
    }

    private async void AddWatermarkButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose watermark image",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Image") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp", "*.tif", "*.tiff"] },
                FilePickerFileTypes.All
            ]
        });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path)) LoadWatermark(path);
    }

    private void WatermarkRotationInput_OnValueChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (_loadingWatermarkControls || _watermark is null) return;
        _watermark.RotationDegrees = DecimalToDouble(e.NewValue, 0);
        WatermarkOverlay.SetRotation(_watermark.RotationDegrees);
        SaveThumbnailPreferences();
    }

    private void WatermarkSizeInput_OnValueChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (_loadingWatermarkControls || _watermark is null) return;
        _watermark.Width = DecimalToDouble(e.NewValue, 30) / 100d;
        WatermarkOverlay.SetWidth(_watermark.Width, notify: false);
        SaveThumbnailPreferences();
    }

    private void OutputSizeInput_OnValueChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        UpdateProjectCanvas();
        RefreshWatermarkPreview();
    }

    private void UpdateProjectCanvas()
    {
        if (ProjectCanvas is null || WidthInput is null || HeightInput is null) return;
        var width = MakeEven(DecimalToInt(WidthInput.Value, 1440));
        var height = MakeEven(DecimalToInt(HeightInput.Value, 1080));
        ProjectCanvas.Width = width;
        ProjectCanvas.Height = height;
        FrameOverlay.SourceWidth = width;
        FrameOverlay.SourceHeight = height;
        WatermarkOverlay.SourceWidth = width;
        WatermarkOverlay.SourceHeight = height;
        FrameOverlay.InvalidateVisual();
        WatermarkOverlay.InvalidateVisual();
    }

    private async void CaptureScreenshotButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var video = TimelineComposition.At(_clips, Timeline.Position, true);
        if (video is null || _screenshots.Count >= 3 || _screenshotsBusy) return;
        var screenshot = new ProjectScreenshot
        {
            ClipId = video.Id,
            SourcePath = video.Media.Path,
            PositionSeconds = Math.Clamp(video.SourceIn + Timeline.Position - video.TimelineStart,
                0, Math.Max(0, video.Media.DurationSeconds - 0.001))
        };
        UpdateScreenshotProcessing(screenshot);
        _screenshotCancellation?.Cancel();
        _screenshotCancellation?.Dispose();
        _screenshotCancellation = new CancellationTokenSource();
        _screenshotsBusy = true;
        RefreshScreenshotsUi();
        ExportStatusText.Text = $"Capturing screenshot at {screenshot.PositionLabel}…";
        try
        {
            screenshot.Thumbnail = await _screenshotService.CreateThumbnailAsync(screenshot, _screenshotCancellation.Token,
                new Progress<ExportProgress>(value => ExportStatusText.Text = "Screenshot · " + value.Status + " · " + value.Detail));
            _screenshots.Add(screenshot);
            RefreshScreenshotsUi();
            ScreenshotList.SelectedIndex = _screenshots.Count - 1;
            UpdateProjectTitle();
            ExportStatusText.Text = $"Screenshot {_screenshots.Count} captured · {screenshot.PositionLabel}";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            screenshot.Thumbnail?.Dispose();
            ExportStatusText.Text = $"Screenshot error: {exception.Message}";
        }
        finally
        {
            _screenshotsBusy = false;
            RefreshScreenshotsUi();
        }
    }

    private void ScreenshotList_OnSelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        DeleteScreenshotButton.IsEnabled = !_screenshotsBusy && ScreenshotList.SelectedIndex >= 0;

    private void DeleteScreenshotButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var index = ScreenshotList.SelectedIndex;
        if (_screenshotsBusy || index < 0 || index >= _screenshots.Count) return;
        _screenshots[index].Thumbnail?.Dispose();
        _screenshots.RemoveAt(index);
        RefreshScreenshotsUi();
        if (_screenshots.Count > 0) ScreenshotList.SelectedIndex = Math.Min(index, _screenshots.Count - 1);
        UpdateProjectTitle();
        ExportStatusText.Text = "Screenshot deleted";
    }

    private async void ExportScreenshotsButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_screenshotsBusy || _screenshots.Count == 0) return;
        try { await RefreshProcessedScreenshotsAsync(); }
        catch (OperationCanceledException) { return; }
        catch (Exception error) { ExportStatusText.Text = "Thumbnail processing error: " + error.Message; return; }
        var composer = new ThumbnailComposerWindow(_screenshots, _screenshotService, _projectName,
            _thumbnailDividerPath, _thumbnailDividerScale, _watermark, new ThumbnailWatermarkLayout
            {
                Enabled = _thumbnailWatermarkEnabled,
                HeightScale = _thumbnailWatermarkHeightScale,
                CropLeft = _thumbnailWatermarkCropLeft,
                CropRight = _thumbnailWatermarkCropRight,
                CropTop = _thumbnailWatermarkCropTop,
                CropBottom = _thumbnailWatermarkCropBottom,
                VerticalOffset = _thumbnailWatermarkVerticalOffset
            }, _thumbnailSplits);
        await composer.ShowDialog(this);
        _thumbnailDividerPath = composer.DividerPath;
        _thumbnailDividerScale = composer.DividerScale;
        _thumbnailSplits = composer.Splits;
        _thumbnailWatermarkEnabled = composer.WatermarkLayout.Enabled;
        _thumbnailWatermarkHeightScale = composer.WatermarkLayout.HeightScale;
        _thumbnailWatermarkCropLeft = composer.WatermarkLayout.CropLeft;
        _thumbnailWatermarkCropRight = composer.WatermarkLayout.CropRight;
        _thumbnailWatermarkCropTop = composer.WatermarkLayout.CropTop;
        _thumbnailWatermarkCropBottom = composer.WatermarkLayout.CropBottom;
        _thumbnailWatermarkVerticalOffset = composer.WatermarkLayout.VerticalOffset;
        SaveThumbnailPreferences();
        RefreshScreenshotsUi();
        ExportStatusText.Text = composer.LastExportPath is null
            ? "Thumbnail composition updated"
            : $"YouTube thumbnail exported · {Path.GetFileName(composer.LastExportPath)}";
    }

    // The overlay must drop its reference before the bitmap is disposed, or the next render reads a disposed bitmap.
    private void ReleaseWatermarkImage()
    {
        WatermarkOverlay?.ClearWatermark();
        _watermark?.Image?.Dispose();
    }

    private void LoadWatermark(string path)
    {
        try
        {
            var image = new Bitmap(path);
            ReleaseWatermarkImage();
            _watermark = new WatermarkSettings
            {
                ImagePath = path,
                Image = image,
                PixelWidth = image.PixelSize.Width,
                PixelHeight = image.PixelSize.Height,
                CenterX = _watermark?.CenterX ?? 0.5,
                CenterY = _watermark?.CenterY ?? 0.5,
                Width = _watermark?.Width ?? 0.3,
                RotationDegrees = _watermark?.RotationDegrees ?? 0
            };
            SelectWatermarkLayer();
            RefreshWatermarkPreview();
            RebuildTimeline();
            ExportStatusText.Text = $"Watermark added · {Path.GetFileName(path)}";
            SaveThumbnailPreferences();
        }
        catch (Exception exception)
        {
            ExportStatusText.Text = $"Watermark error: {exception.Message}";
        }
    }

    private void SelectWatermarkLayer()
    {
        if (_watermark is null) return;
        _watermarkSelected = true;
        Timeline.WatermarkSelected = true;
        Timeline.InvalidateVisual();
        WatermarkInspectorPanel.IsVisible = true;
        InspectorTabs.SelectedIndex = 1;
        WatermarkFileText.Text = Path.GetFileName(_watermark.ImagePath);
        _loadingWatermarkControls = true;
        WatermarkRotationInput.Value = (decimal)_watermark.RotationDegrees;
        WatermarkSizeInput.Value = (decimal)(_watermark.Width * 100);
        _loadingWatermarkControls = false;
        FrameOverlay.IsHitTestVisible = false;
        WatermarkOverlay.IsSelected = true;
        WatermarkOverlay.IsHitTestVisible = true;
        RefreshWatermarkPreview();
    }

    private void SelectVideoLayer()
    {
        _watermarkSelected = false;
        Timeline.WatermarkSelected = false;
        Timeline.InvalidateVisual();
        WatermarkInspectorPanel.IsVisible = false;
        FrameOverlay.IsHitTestVisible = true;
        WatermarkOverlay.IsSelected = false;
        WatermarkOverlay.IsHitTestVisible = false;
        WatermarkOverlay.InvalidateVisual();
    }

    private void OutputProcessingToggle_OnChanged(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (ExportWatermarkToggle is null || DeinterlaceToggle is null || WatermarkOverlay is null) return;
        RefreshWatermarkPreview();
        ScheduleEditCheckpoint();
    }

    private void RefreshWatermarkPreview()
    {
        var clip = SelectedClip;
        WatermarkOverlay.IsVisible = ExportWatermarkToggle.IsChecked == true && _watermark?.Image is not null && TimelineComposition.At(_clips, Timeline.Position, true) is not null;
        if (_watermark?.Image is null)
        {
            WatermarkOverlay.ClearWatermark();
            return;
        }
        if (clip is null) return;
        WatermarkOverlay.OutputWidth = MakeEven(DecimalToInt(WidthInput.Value, 1440));
        WatermarkOverlay.OutputHeight = MakeEven(DecimalToInt(HeightInput.Value, 1080));
        WatermarkOverlay.SetFrame(_projectCropLeft, _projectCropTop, _projectCropWidth, _projectCropHeight);
        WatermarkOverlay.SetWatermark(_watermark.Image, _watermark.CenterX, _watermark.CenterY,
            _watermark.Width, _watermark.RotationDegrees);
        WatermarkOverlay.IsSelected = _watermarkSelected && !_fullscreenPreview;
        WatermarkOverlay.IsHitTestVisible = _watermarkSelected && !_fullscreenPreview;
    }

    private void SplitClip(ProjectClip clip, double timelinePosition)
    {
        var clipIndex = _clips.IndexOf(clip);
        if (clipIndex < 0) return;
        var offset = timelinePosition - clip.TimelineStart;
        var minimum = MinimumDuration(clip.Media);
        if (offset < minimum || clip.Duration - offset < minimum) return;

        var splitSource = clip.SourceIn + offset;
        var splitAudio = Math.Clamp(clip.AudioIn + offset, clip.AudioIn, clip.AudioOut);
        var originalSourceOut = clip.SourceOut;
        var originalAudioOut = clip.AudioOut;
        var right = new ProjectClip(clip.Media)
        {
            Thumbnail = clip.Thumbnail,
            AudioAnalysis = clip.AudioAnalysis,
            TimelineStart = timelinePosition,
            SourceIn = splitSource,
            SourceOut = originalSourceOut,
            AudioIn = clip.AudioLinked ? splitSource : splitAudio,
            AudioOut = originalAudioOut,
            HasVideo = clip.HasVideo,
            HasAudio = clip.HasAudio,
            AudioLinked = clip.AudioLinked,
            AudioTrack = clip.AudioTrack,
            AudioShiftMilliseconds = clip.AudioShiftMilliseconds,
            Denoise = clip.Denoise,
            NoiseProfile = clip.NoiseProfile,
            Brightness = clip.Brightness,
            Contrast = clip.Contrast,
            Saturation = clip.Saturation,
            // The intro belongs to the clip start, so the right half begins without it.
            IntroDuration = clip.IntroDuration,
            // Censor boxes are timed in source seconds, so each half keeps the ones it covers.
            Censors = Censors.Clone(clip.Censors),
            AudioGainDb = clip.AudioGainDb,
            AudioDenoise = clip.AudioDenoise,
        };
        clip.SourceOut = splitSource;
        clip.AudioOut = clip.AudioLinked ? splitSource : splitAudio;
        _clips.Insert(clipIndex + 1, right);
        _selectedClipIndex = clipIndex;
        RebuildTimeline();
        UpdateProjectTitle();
        UpdateSelectionUi();
        ExportStatusText.Text = $"Clip split at {FormatTime(timelinePosition)}";
    }

    private void DeleteClipButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        DeleteSelectedClip();

    private void DeleteSelectedClip()
    {
        var clip = SelectedClip;
        if (clip is null) return;
        _frameSeeks.Cancel();
        _preview.Stop();
        var removedIndex = _selectedClipIndex;
        _clips.RemoveAt(removedIndex);

        if (_clips.Count > 0)
        {
            _selectedClipIndex = Math.Min(removedIndex, _clips.Count - 1);
            SelectClip(_selectedClipIndex, seekToStart: true);
        }
        else
        {
            _selectedClipIndex = -1;
            _media = null;
            _position = 0;
            PreviewPlaceholder.IsVisible = true;
            PreviewImage.Opacity = 0;
            FrameOverlay.IsVisible = false;
            WatermarkOverlay.IsVisible = false;
            PlayButton.IsEnabled = false;
            ExportButton.IsEnabled = false;
            RebuildTimeline();
        }
        UpdateProjectTitle();
        RefreshScreenshotsUi();
        ExportStatusText.Text = $"Clip deleted · timeline gap preserved";
    }

    private void SchedulePlaybackRestartForAudioChange()
    {
        if (_media is null || !_preview.IsPlaying) return;
        _preview.Stop();
        SetPlaybackIcon(false);
        _audioSettingsCancellation?.Cancel();
        _audioSettingsCancellation?.Dispose();
        _audioSettingsCancellation = new CancellationTokenSource();
        var token = _audioSettingsCancellation.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(160, token);
                await Dispatcher.UIThread.InvokeAsync(() => PlayButton_OnClick(null, new Avalonia.Interactivity.RoutedEventArgs()));
            }
            catch (OperationCanceledException)
            {
            }
        }, token);
    }

    private async void MainWindow_OnKeyDown(object? sender, KeyEventArgs e)
    {
        var editingText = IsEditingText(e.Source);
        if (!editingText && e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key is Key.Z or Key.Y)
        {
            await ReplayEditAsync(e.Key == Key.Y || e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            e.Handled = true;
            return;
        }
        ScheduleEditCheckpoint();
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            if (e.Key == Key.S)
            {
                await SaveProjectAsync(e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                e.Handled = true;
            }
            else if (e.Key == Key.N)
            {
                NewProjectButton_OnClick(null, new Avalonia.Interactivity.RoutedEventArgs());
                e.Handled = true;
            }
            else if (e.Key == Key.O)
            {
                OpenProjectButton_OnClick(null, new Avalonia.Interactivity.RoutedEventArgs());
                e.Handled = true;
            }
            else if (e.Key == Key.W)
            {
                CloseProjectMenuItem_OnClick(null, new Avalonia.Interactivity.RoutedEventArgs());
                e.Handled = true;
            }
            else if (e.Key == Key.Q)
            {
                ExitMenuItem_OnClick(null, new Avalonia.Interactivity.RoutedEventArgs());
                e.Handled = true;
            }
            else if (e.Key == Key.OemComma)
            {
                PreferencesMenuItem_OnClick(null, new Avalonia.Interactivity.RoutedEventArgs());
                e.Handled = true;
            }
        }
        if (e.Handled || editingText) return;
        if (e.Key == Key.A)
        {
            SelectToolButton_OnClick(null, new Avalonia.Interactivity.RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.B)
        {
            BladeToolButton_OnClick(null, new Avalonia.Interactivity.RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.N)
        {
            SnappingButton.IsChecked = SnappingButton.IsChecked != true;
            Timeline.SnappingEnabled = SnappingButton.IsChecked == true;
            e.Handled = true;
        }
        else if (e.Key == Key.Delete)
        {
            DeleteSelectedClip();
            e.Handled = true;
        }
        else if (e.Key == Key.I)
        {
            MarkInButton_OnClick(null, new Avalonia.Interactivity.RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.O)
        {
            MarkOutButton_OnClick(null, new Avalonia.Interactivity.RoutedEventArgs());
            e.Handled = true;
        }
        else if (_media is not null && e.Key is Key.Left or Key.Right)
        {
            var frameStep = 1 / Math.Max(1, _media.FramesPerSecond);
            await SeekToAsync(_position + (e.Key == Key.Left ? -frameStep : frameStep));
            e.Handled = true;
        }
    }

    private FrameSeekRequest CreateFrameSeekRequest(bool quickPreview)
    {
        var video = TimelineComposition.At(_clips, Timeline.Position, true);
        var media = video?.Media ?? _media!;
        var position = video is null ? _position : video.SourceIn + Timeline.Position - video.TimelineStart;
        return new FrameSeekRequest(media, Math.Clamp(position, 0, Math.Max(0, media.DurationSeconds - 0.001)),
            quickPreview, video is not null, video?.Denoise ?? Hqdn3dPreset.Off, media.FieldOrder, video?.NoiseProfile);
    }

    private void ScheduleFrameSeek(bool quickPreview = true)
    {
        CancelDenoiseRefresh();
        if (_media is null) return;
        if (_preview.IsPlaying) _preview.Stop();
        SetPlaybackIcon(false);
        var request = CreateFrameSeekRequest(quickPreview);
        _previewSourcePath = request.Media.Path;
        _frameSeeks.Request(request);
    }

    private async Task SeekToAsync(double position)
    {
        if (_media is null) return;
        _preview.Stop();
        _position = Math.Clamp(position, _inPoint, _outPoint);
        var clip = SelectedClip;
        if (clip is not null) Timeline.Position = clip.TimelineStart + (_position - clip.SourceIn);
        CurrentTimeText.Text = FormatTime(_position);
        await ShowCurrentFrameAsync();
    }

    private async Task ShowCurrentFrameAsync()
    {
        CancelDenoiseRefresh();
        if (_media is null) return;
        _frameSeeks.Cancel();
        _preview.Stop();
        try
        {
            var request = CreateFrameSeekRequest(false);
            _previewSourcePath = request.Media.Path;
            await _preview.ShowFrameAsync(request.Media.Path, request.Position,
                request.Media.Width, request.Media.Height, hasVideo: request.HasVideo, denoise: request.Denoise, fieldOrder: request.FieldOrder, noiseProfile: request.NoiseProfile);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task LoadWaveformAsync(ProjectClip clip)
    {
        _waveformCancellation ??= new CancellationTokenSource();
        var token = _waveformCancellation.Token;
        try
        {
            var analysis = await _waveformService.BuildAsync(clip.Media.Path, clip.Media.DurationSeconds, cancellationToken: token);
            if (!token.IsCancellationRequested && (_clips.Contains(clip) || _mediaPool.Contains(clip)))
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    clip.AudioAnalysis = analysis;
                    foreach (var timelineClip in _clips.Where(item => item.Media.Path == clip.Media.Path))
                        timelineClip.AudioAnalysis = analysis;
                    Timeline.InvalidateVisual();
                    if (ReferenceEquals(SelectedClip, clip))
                    {
                        _leftLevels = analysis.LeftLevels;
                        _rightLevels = analysis.RightLevels;
                        UpdateVu(_position);
                    }
                });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            await Dispatcher.UIThread.InvokeAsync(() => ExportStatusText.Text = $"Waveform unavailable: {exception.Message}");
        }
    }

    private void MediaList_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingClipControls || MediaList.SelectedIndex < 0 || MediaList.SelectedIndex >= _mediaPool.Count) return;
        var asset = _mediaPool[MediaList.SelectedIndex];
        ViewerFormat.Text = $"SOURCE · {asset.Media.FileName} · drag to timeline";
        FrameOverlay.IsVisible = false;
    }

    private async void MediaList_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var item = e.Source as ListBoxItem ?? (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>();
        var index = item?.DataContext is ProjectClip asset ? _mediaPool.IndexOf(asset) : -1;
        if (index < 0 || index >= _mediaPool.Count) return;
        MediaList.SelectedIndex = index;
        if (!e.GetCurrentPoint(MediaList).Properties.IsLeftButtonPressed)
        {
            if (e.GetCurrentPoint(MediaList).Properties.IsRightButtonPressed && item is not null)
            {
                var menu = new ContextMenu();
                var media = _mediaPool[index].Media;
                void AddChoice(string title, bool video, bool audio, int? track = null)
                {
                    var choice = new MenuItem { Header = title,
                        IsEnabled = (!video || media.HasVideoStream) &&
                            (video || !audio || !media.AudioDescription.StartsWith("No audio", StringComparison.OrdinalIgnoreCase)) };
                    choice.Click += (_, _) => AddPoolItemToTimeline(index, _clips.Count, video, audio, track);
                    menu.Items.Add(choice);
                }
                AddChoice("Insert Video and Audio", true, true);
                AddChoice("Insert Video Only", true, false);
                AddChoice("Insert Audio Only on A1 at Playhead", false, true, 1);
                AddChoice("Insert Audio Only on A2 at Playhead", false, true, 2);
                menu.Open(item);
                e.Handled = true;
            }
            return;
        }
        var transfer = new DataTransfer();
        transfer.Add(DataTransferItem.Create(MediaPoolIndexFormat, new MediaPoolDragPayload(index)));
        await DragDrop.DoDragDropAsync(e, transfer, DragDropEffects.Copy);
    }

    private void MediaList_OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (MediaList.SelectedIndex >= 0) AddPoolItemToTimeline(MediaList.SelectedIndex, _clips.Count);
    }

    private void MediaPool_OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.TryGetFiles() is { Length: > 0 } ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private async void MediaPool_OnDrop(object? sender, DragEventArgs e)
    {
        var paths = GetDroppedVideoPaths(e);
        if (paths.Count > 0) await ImportMediaAsync(paths);
    }

    private void Timeline_OnDragOver(object? sender, DragEventArgs e)
    {
        var hasPoolItem = e.DataTransfer.TryGetValue(MediaPoolIndexFormat) is not null;
        var hasFiles = e.DataTransfer.TryGetFiles() is { Length: > 0 };
        e.DragEffects = hasPoolItem || hasFiles ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private async void Timeline_OnDrop(object? sender, DragEventArgs e)
    {
        var imagePath = GetDroppedImagePaths(e).FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(imagePath))
        {
            LoadWatermark(imagePath);
            return;
        }
        var position = Timeline.GetTimelinePosition(e.GetPosition(Timeline).X);
        var insertionIndex = GetInsertionIndex(position);
        // Dropping on A1/A2 places the audio there at the drop point; audio files always go to an audio track.
        var dropTrack = Timeline.AudioTrackAt(e.GetPosition(Timeline).Y);
        var poolIndex = e.DataTransfer.TryGetValue(MediaPoolIndexFormat);
        if (poolIndex is not null)
        {
            var dropped = poolIndex.Index >= 0 && poolIndex.Index < _mediaPool.Count ? _mediaPool[poolIndex.Index].Media : null;
            if (dropTrack > 0 && dropped is { HasVideoStream: false })
                AddPoolItemToTimeline(poolIndex.Index, insertionIndex, false, true, dropTrack, Math.Max(0, position));
            else AddPoolItemToTimeline(poolIndex.Index, insertionIndex);
            return;
        }

        var paths = GetDroppedVideoPaths(e);
        if (paths.Count == 0) return;
        var newIndices = await ImportMediaAsync(paths);
        foreach (var index in newIndices) AddPoolItemToTimeline(index, insertionIndex++);
    }

    private async Task<List<int>> ImportMediaAsync(IReadOnlyList<string> paths)
    {
        var added = new List<int>();
        foreach (var path in paths)
        {
            if (!IsMediaPath(path)) continue;
            var existing = _mediaPool.FindIndex(item => string.Equals(item.Media.Path, path, StringComparison.Ordinal));
            if (existing >= 0)
            {
                added.Add(existing);
                continue;
            }
            ExportStatusText.Text = $"Analyzing: {Path.GetFileName(path)}";
            var media = await _probe.ProbeAsync(path);
            var asset = new ProjectClip(media)
            {
                Thumbnail = await _thumbnailService.CreateAsync(path, media.DurationSeconds)
            };
            _mediaPool.Add(asset);
            added.Add(_mediaPool.Count - 1);
            _ = LoadWaveformAsync(asset);
        }
        RefreshMediaPoolUi();
        if (added.Count > 0) MediaList.SelectedIndex = added[0];
        UpdateProjectTitle();
        ExportStatusText.Text = "Media ready · drag a clip to the timeline";
        return added;
    }

    private void AddPoolItemToTimeline(int poolIndex, int insertionIndex, bool hasVideo = true, bool hasAudio = true,
        int? audioTrack = null, double? audioPosition = null)
    {
        if (poolIndex < 0 || poolIndex >= _mediaPool.Count) return;
        var source = _mediaPool[poolIndex];
        CommitEdit();
        var clip = new ProjectClip(source.Media)
        {
            AudioAnalysis = source.AudioAnalysis, Thumbnail = source.Thumbnail,
            HasVideo = hasVideo && source.Media.HasVideoStream,
            HasAudio = hasAudio && !source.Media.AudioDescription.StartsWith("No audio", StringComparison.OrdinalIgnoreCase)
        };
        if (!clip.HasVideo)
        {
            if (!clip.HasAudio) return;
            var position = audioPosition ?? Timeline.Position;
            // Music files default to A2 so they sit under the tape audio; audio taken from a video defaults to A1.
            var tracks = audioTrack is { } requested ? [requested]
                : source.Media.HasVideoStream ? new[] { 1, 2 } : [2, 1];
            insertionIndex = -1;
            foreach (var track in tracks)
            {
                clip.AudioTrack = track;
                insertionIndex = TimelineInsertion.InsertAudioAt(_clips, clip, position);
                if (insertionIndex >= 0) break;
            }
            if (insertionIndex < 0)
            {
                var names = string.Join(" and ", tracks.Select(track => $"A{track}"));
                ExportStatusText.Text = $"{names} {(tracks.Length == 1 ? "is" : "are")} occupied in this range. Move or trim the existing audio, or move the playhead to a free range.";
                return;
            }
        }
        else
        {
            insertionIndex = Math.Clamp(insertionIndex, 0, _clips.Count);
            if (insertionIndex >= _clips.Count)
            {
                clip.TimelineStart = _clips.Count == 0 ? 0 : _clips.Max(item => item.TimelineStart + item.Duration);
            }
            else
            {
                clip.TimelineStart = _clips[insertionIndex].TimelineStart;
                for (var i = insertionIndex; i < _clips.Count; i++) _clips[i].TimelineStart += clip.Duration;
            }
            _clips.Insert(insertionIndex, clip);
        }
        PreviewPlaceholder.IsVisible = false;
        PreviewImage.Opacity = 1;
        PlayButton.IsEnabled = true;
        ExportButton.IsEnabled = true;
        SelectClip(insertionIndex, seekToStart: true);
        UpdateProjectTitle();
        _ = ShowCurrentFrameAsync();
        ScheduleEditCheckpoint();
    }

    private int GetInsertionIndex(double timelinePosition)
    {
        for (var i = 0; i < _clips.Count; i++)
            if (timelinePosition < _clips[i].TimelineStart + _clips[i].Duration / 2) return i;
        return _clips.Count;
    }

    private static List<string> GetDroppedVideoPaths(DragEventArgs e) =>
        e.DataTransfer.TryGetFiles()?.Select(item => item.TryGetLocalPath()).Where(path => path is not null && IsMediaPath(path)).Cast<string>().ToList() ?? [];

    private static List<string> GetDroppedImagePaths(DragEventArgs e) =>
        e.DataTransfer.TryGetFiles()?.Select(item => item.TryGetLocalPath()).Where(path => path is not null && IsImagePath(path)).Cast<string>().ToList() ?? [];

    private static readonly string[] AudioExtensions = [".mp3", ".wav", ".flac", ".m4a", ".aac", ".ogg", ".opus", ".wma", ".aif", ".aiff", ".mka"];

    private static bool IsMediaPath(string path) => IsVideoPath(path) ||
        AudioExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private static bool IsVideoPath(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Equals(".mov", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".mkv", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".mxf", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".avi", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".mts", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".m2ts", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsImagePath(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".webp", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".bmp", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".tif", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".tiff", StringComparison.OrdinalIgnoreCase);
    }

    private void SelectClip(int index, bool seekToStart)
    {
        if (index < 0 || index >= _clips.Count) return;
        var playheadPosition = Timeline.Position;
        if (index != _selectedClipIndex)
        {
            _frameSeeks.Cancel();
            _preview.Stop();
        }
        _selectedClipIndex = index;
        var clip = _clips[index];
        _media = clip.Media;
        _inPoint = clip.SourceIn;
        _outPoint = clip.SourceOut;
        _audioInPoint = clip.AudioIn;
        _audioOutPoint = clip.AudioOut;
        if (seekToStart || _position < _inPoint || _position > _outPoint) _position = _inPoint;

        _loadingClipControls = true;
        AudioShiftInput.Value = clip.AudioShiftMilliseconds;
        AudioGainSlider.Value = clip.AudioGainDb;
        LoadVideoColorControls(clip);
        AudioLinkButton.IsChecked = clip.AudioLinked;
        AudioLinkButton.Content = clip.AudioLinked ? "🔗 A1 linked" : "⛓ A1 unlinked";
        MediaList.SelectedIndex = _mediaPool.FindIndex(asset => asset.Media.Path == clip.Media.Path);
        _loadingClipControls = false;

        _leftLevels = clip.AudioAnalysis?.LeftLevels ?? [];
        _rightLevels = clip.AudioAnalysis?.RightLevels ?? [];
        ViewerFormat.Text = clip.Media.HasVideoStream
            ? $"{clip.Media.FileName} · {clip.Media.Width}×{clip.Media.Height} · EXPORT TFF"
            : $"{clip.Media.FileName} · audio only · {clip.Media.AudioDescription}";
        UpdateAudioTrackText(clip);
        AudioShiftInput.IsEnabled = clip.HasAudio;
        AudioGainSlider.IsEnabled = clip.HasAudio;
        FrameOverlay.SetFrame(_projectCropLeft, _projectCropTop, _projectCropWidth, _projectCropHeight);
        FrameOverlay.IsVisible = !_fullscreenPreview && TimelineComposition.At(_clips, Timeline.Position, true) is not null;
        RefreshWatermarkPreview();
        DurationText.Text = FormatTime(clip.Media.DurationSeconds);
        RebuildTimeline();
        Timeline.Position = seekToStart
            ? clip.TimelineStart + Math.Clamp(_position - clip.SourceIn, 0, clip.Duration)
            : playheadPosition;
        FrameOverlay.IsVisible = !_fullscreenPreview && TimelineComposition.At(_clips, Timeline.Position, true) is not null;
        RefreshWatermarkPreview();
        UpdateSelectionUi();
        UpdateVu(_position);
        RefreshScreenshotsUi();
    }

    private void RebuildTimeline()
    {
        UpdateExportTestButton();
        var selectedClip = SelectedClip;
        _clips.Sort((left, right) => left.TimelineStart.CompareTo(right.TimelineStart));
        if (selectedClip is not null) _selectedClipIndex = _clips.IndexOf(selectedClip);
        ScheduleEditCheckpoint();
        var projectEnd = _clips.Count == 0 ? 0.04 : _clips.Max(clip => clip.TimelineStart + clip.Duration);
        var timelineWasEmpty = Timeline.Clips.Count == 0;
        Timeline.Clips = _clips.ToArray();
        Timeline.SetProjectDuration(projectEnd, fitTimeline: timelineWasEmpty && _clips.Count > 0);
        Timeline.SelectedClipIndex = _selectedClipIndex;
        Timeline.HasWatermark = _watermark is not null;
        Timeline.WatermarkSelected = _watermarkSelected;
        Timeline.WatermarkName = _watermark is null ? string.Empty : Path.GetFileName(_watermark.ImagePath);
        TimelineEmptyHint.IsVisible = _clips.Count == 0;
        AudioLinkButton.IsEnabled = SelectedClip is { HasVideo: true, HasAudio: true };
        if (_clips.Count == 0) FrameOverlay.IsVisible = false;
        if (SelectedClip is { } selected)
        {
            Timeline.InPoint = selected.TimelineStart;
            Timeline.OutPoint = selected.TimelineStart + selected.Duration;
            Timeline.AudioInPoint = selected.TimelineStart;
            Timeline.AudioOutPoint = selected.TimelineStart + selected.Duration;
            Timeline.AudioLinked = selected.AudioLinked;
        }
        Timeline.InvalidateVisual();
    }

    private int FindClipAtTimelinePosition(double position) => TimelineNavigation.ClipAtPosition(_clips, position);

    private ExportSettings ReadExportSettings()
    {
        var preset = (PresetCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Medium";
        return new ExportSettings
        {
            EnableDeinterlace = DeinterlaceToggle.IsChecked == true,
            EnableWatermark = ExportWatermarkToggle.IsChecked == true,
            QtgmcPreset = preset,
            SourceMatch = DecimalToInt(SourceMatchInput.Value, 2),
            QtgmcSharpness = DecimalToDouble(QtgmcSharpnessInput.Value, 0.15),
            EnableQtgmcGpu = QtgmcGpuToggle.IsChecked == true,
            QtgmcGpuDeviceIndex = GpuCombo.SelectedItem is GpuDevice gpu ? gpu.VulkanIndex : _savedQtgmcGpuIndex,
            GpuName = (GpuCombo.SelectedItem as GpuDevice)?.Name ?? _savedGpuName,
            OutputWidth = MakeEven(DecimalToInt(WidthInput.Value, 1440)),
            OutputHeight = MakeEven(DecimalToInt(HeightInput.Value, 1080)),
            EnableFineSharp = FineSharpToggle.IsChecked == true,
            FineSharpStrength = DecimalToDouble(FineSharpInput.Value, 2.5),
            FineSharpEqualization = DecimalToDouble(FineSharpCstrInput.Value, 1),
            FineSharpBeforeUpscale = FineSharpBeforeUpscaleToggle.IsChecked == true,
            VideoCodec = VideoCodecCombo.SelectedIndex == 1 ? "av1" : "hevc",
            CqpQuality = DecimalToInt(CqpQualityInput.Value, 23),
            AudioShiftMilliseconds = DecimalToInt(AudioShiftInput.Value, 0),
            AudioGainDb = AudioGainSlider.Value,
            CropLeft = _projectCropLeft,
            CropTop = _projectCropTop,
            CropWidth = _projectCropWidth,
            CropHeight = _projectCropHeight,
            VspipePath = _toolPaths.Vspipe,
            QsvEncPath = _toolPaths.Encoder,
            ExtraPluginPath = _toolPaths.Plugins
        };
    }

    private void UpdateSelectionUi()
    {
        InOutText.Text = Timeline.AudioLinked
            ? $"IN {FormatTime(_inPoint)}     OUT {FormatTime(_outPoint)}"
            : $"V {FormatTime(_inPoint)}–{FormatTime(_outPoint)}   A {FormatTime(_audioInPoint)}–{FormatTime(_audioOutPoint)}";
        SelectionDurationText.Text = $"Selection: {FormatTime(Math.Max(0, _outPoint - _inPoint))}";
    }

    // Shows the louder of the audible tracks at the playhead, after each clip's gain.
    private void UpdateVu(double videoPosition)
    {
        var left = 0d;
        var right = 0d;
        for (var track = 1; track <= TimelineComposition.AudioTrackCount; track++)
        {
            if (IsAudioTrackMuted(track)) continue;
            var audio = TimelineComposition.AudioAt(_clips, Timeline.Position, track);
            if (audio?.AudioAnalysis is not { } analysis || analysis.LeftLevels.Length == 0) continue;
            var audioPosition = AudioTiming.SourcePosition(audio.SourceIn + Timeline.Position - audio.TimelineStart,
                audio.SourceIn, audio.AudioIn, audio.AudioLinked, audio.AudioShiftMilliseconds);
            if (audioPosition < AudioTiming.SourceStart(audio.AudioLinked, audio.AudioIn) ||
                audioPosition > AudioTiming.SourceEnd(audio.AudioLinked, audio.AudioOut, audio.Media.DurationSeconds)) continue;
            var index = Math.Clamp((int)(audioPosition / audio.Media.DurationSeconds * analysis.LeftLevels.Length), 0, analysis.LeftLevels.Length - 1);
            var gain = Math.Pow(10, audio.AudioGainDb / 20d);
            left = Math.Max(left, analysis.LeftLevels[index] * gain);
            right = Math.Max(right, analysis.RightLevels[index] * gain);
        }
        SetVu(left, right);
    }

    private void SetVu(double left, double right)
    {
        VuLeft.Value = AudioLevelMeter.Position(left);
        VuRight.Value = AudioLevelMeter.Position(right);
        VuLeft.Foreground = new SolidColorBrush(Color.Parse(AudioLevelMeter.Color(left)));
        VuRight.Foreground = new SolidColorBrush(Color.Parse(AudioLevelMeter.Color(right)));
        VuLeftText.Text = AudioLevelMeter.Label(left);
        VuRightText.Text = AudioLevelMeter.Label(right);
    }

    private void SetBusy(bool busy, string? status = null)
    {
        _editorBusy = busy;
        UpdateRecentProjectsAvailability();
        UpdateHistoryMenu();
        if (!busy) ScheduleEditCheckpoint();
        OpenButton.IsEnabled = !busy;
        LiveCaptureButton.IsEnabled = !busy;
        if (busy) ExportButton.IsEnabled = false;
        else ExportButton.IsEnabled = _clips.Count > 0 && _exportCancellation is null;
        UpdateExportTestButton();
        if (!string.IsNullOrWhiteSpace(status)) ExportStatusText.Text = status;
    }

    private void SetExporting(bool exporting)
    {
        _editorBusy = exporting;
        UpdateRecentProjectsAvailability();
        UpdateHistoryMenu();
        OpenButton.IsEnabled = !exporting;
        LiveCaptureButton.IsEnabled = !exporting;
        ExportButton.IsEnabled = !exporting && _media is not null;
        UpdateExportTestButton();
        CancelExportButton.IsVisible = exporting;
        if (exporting) ExportProgressBar.Value = 0;
    }

    private void SetProjectFrame(double left, double top, double width, double height)
    {
        ScheduleEditCheckpoint();
        _projectCropWidth = Math.Clamp(width, 0.05, 1);
        _projectCropHeight = Math.Clamp(height, 0.05, 1);
        _projectCropLeft = Math.Clamp(left, 0, 1 - _projectCropWidth);
        _projectCropTop = Math.Clamp(top, 0, 1 - _projectCropHeight);
        FrameOverlay.SetFrame(_projectCropLeft, _projectCropTop, _projectCropWidth, _projectCropHeight);
        WatermarkOverlay.SetFrame(_projectCropLeft, _projectCropTop, _projectCropWidth, _projectCropHeight);
    }

    private double MinimumCutLength() => 1 / Math.Max(1, _media?.FramesPerSecond ?? 25);
    private static int DecimalToInt(decimal? value, int fallback) => value is null ? fallback : decimal.ToInt32(value.Value);
    private static double DecimalToDouble(decimal? value, double fallback) => value is null ? fallback : decimal.ToDouble(value.Value);
    private static int MakeEven(int value) => value % 2 == 0 ? value : value + 1;

    private static string FormatTime(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}.{time.Milliseconds:000}";
    }
}
