using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Controls;

public enum TimelineTool { Select, Blade }

public sealed class TrimTimeline : Control
{
    private enum DragTarget { None, Position, Clip, VideoIn, VideoOut, AudioIn, AudioOut }

    private const double LeftPadding = 12;
    private const double RightPadding = 12;
    private const double WatermarkTop = 31;
    private const double VideoTop = 82;
    private const double AudioTop = 133;
    private const double Audio2Top = 184;
    private const double TrackHeight = 40;
    private DragTarget _dragTarget;
    private double _dragInitialTimelineValue;
    private double _dragInitialSourceValue;
    private double _dragInitialClipStart;
    private double _dragPlayhead;
    private ProjectClip? _dragClip;
    private int _dragPointerTrack;
    private double _scrubPointerX;
    private readonly System.Diagnostics.Stopwatch _scrubScrollClock = new();
    private readonly DispatcherTimer _scrubScrollTimer;
    private readonly TimelineViewport _viewport = new();
    private float[] _waveform = [];
    private IReadOnlyList<ProjectClip> _clips = [];

    public static readonly StyledProperty<double> DurationProperty =
        AvaloniaProperty.Register<TrimTimeline, double>(nameof(Duration), 1);
    public static readonly StyledProperty<double> PositionProperty =
        AvaloniaProperty.Register<TrimTimeline, double>(nameof(Position));
    public static readonly StyledProperty<double> InPointProperty =
        AvaloniaProperty.Register<TrimTimeline, double>(nameof(InPoint));
    public static readonly StyledProperty<double> OutPointProperty =
        AvaloniaProperty.Register<TrimTimeline, double>(nameof(OutPoint), 1);
    public static readonly StyledProperty<double> AudioInPointProperty =
        AvaloniaProperty.Register<TrimTimeline, double>(nameof(AudioInPoint));
    public static readonly StyledProperty<double> AudioOutPointProperty =
        AvaloniaProperty.Register<TrimTimeline, double>(nameof(AudioOutPoint), 1);
    public static readonly StyledProperty<bool> AudioLinkedProperty =
        AvaloniaProperty.Register<TrimTimeline, bool>(nameof(AudioLinked), true);

    public double Duration { get => GetValue(DurationProperty); set => SetValue(DurationProperty, value); }
    public double Position { get => GetValue(PositionProperty); set => SetValue(PositionProperty, value); }
    public double InPoint { get => GetValue(InPointProperty); set => SetValue(InPointProperty, value); }
    public double OutPoint { get => GetValue(OutPointProperty); set => SetValue(OutPointProperty, value); }
    public double AudioInPoint { get => GetValue(AudioInPointProperty); set => SetValue(AudioInPointProperty, value); }
    public double AudioOutPoint { get => GetValue(AudioOutPointProperty); set => SetValue(AudioOutPointProperty, value); }
    public bool AudioLinked { get => GetValue(AudioLinkedProperty); set => SetValue(AudioLinkedProperty, value); }
    public double ZoomLevel => Duration / Math.Max(0.001, ViewDuration);
    public double ViewStart => _viewport.Start;
    public double VisibleDuration => ViewDuration;
    public double ScrollDuration => _viewport.ScrollDuration;
    public int SelectedClipIndex { get; set; } = -1;
    public TimelineTool ActiveTool { get; set; } = TimelineTool.Select;
    public bool SnappingEnabled { get; set; } = true;
    public bool HasWatermark { get; set; }
    public bool WatermarkSelected { get; set; }
    public string WatermarkName { get; set; } = string.Empty;
    // Indexed by audio track number - 1; muted lanes are dimmed.
    public bool[] MutedAudioTracks { get; set; } = new bool[TimelineComposition.AudioTrackCount];

    public IReadOnlyList<ProjectClip> Clips
    {
        get => _clips;
        set
        {
            _clips = value ?? [];
            InvalidateVisual();
        }
    }

    public float[] Waveform
    {
        get => _waveform;
        set
        {
            _waveform = value ?? [];
            InvalidateVisual();
        }
    }

    public event EventHandler<double>? PositionChanged;
    public event EventHandler<double>? InPointChanged;
    public event EventHandler<double>? OutPointChanged;
    public event EventHandler<double>? AudioInPointChanged;
    public event EventHandler<double>? AudioOutPointChanged;
    public event EventHandler<double>? ZoomChanged;
    public event Action? ViewChanged;
    public event Action? EditStarted;
    public event Action? EditCompleted;
    public event Action? ScrubCompleted;
    public event EventHandler<int>? ClipSelected;
    public event Action<ProjectClip, double>? ClipMoved;
    public event Action<ProjectClip>? ClipTrackChanged;
    public event Action<ProjectClip, double>? ClipSplitRequested;
    public event Action? WatermarkLayerSelected;

    static TrimTimeline()
    {
        AffectsRender<TrimTimeline>(DurationProperty, PositionProperty, InPointProperty, OutPointProperty,
            AudioInPointProperty, AudioOutPointProperty, AudioLinkedProperty);
    }

    public TrimTimeline()
    {
        _scrubScrollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _scrubScrollTimer.Tick += (_, _) => AdvanceScrubScroll();
        DetachedFromVisualTree += (_, _) => FinishDrag(notify: false);
        MinHeight = 238;
        Cursor = new Cursor(StandardCursorType.Hand);
        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += (_, e) =>
        {
            FinishDrag();
            e.Pointer.Capture(null);
        };
        PointerCaptureLost += (_, _) => FinishDrag();
        PointerWheelChanged += OnPointerWheelChanged;
    }

    private void FinishDrag(bool notify = true)
    {
        var wasEditing = _dragTarget is DragTarget.Clip or DragTarget.VideoIn or DragTarget.VideoOut
            or DragTarget.AudioIn or DragTarget.AudioOut;
        var wasScrubbing = _dragTarget == DragTarget.Position;
        _scrubScrollTimer.Stop();
        _scrubScrollClock.Reset();
        _dragTarget = DragTarget.None;
        _dragClip = null;
        Cursor = new Cursor(StandardCursorType.Hand);
        if (notify && wasEditing) EditCompleted?.Invoke();
        if (notify && wasScrubbing) ScrubCompleted?.Invoke();
    }

    private void AdvanceScrubScroll()
    {
        if (_dragTarget != DragTarget.Position) return;
        var elapsed = _scrubScrollClock.Elapsed.TotalSeconds;
        _scrubScrollClock.Restart();
        if (!_viewport.ScrollWhileScrubbing(_scrubPointerX, LeftPadding, TrackWidth, elapsed)) return;
        ApplyPointer(FromX(_scrubPointerX));
        ViewChanged?.Invoke();
    }

    public void LinkAudioToVideo()
    {
        AudioLinked = true;
        AudioInPoint = InPoint;
        AudioOutPoint = OutPoint;
        AudioInPointChanged?.Invoke(this, AudioInPoint);
        AudioOutPointChanged?.Invoke(this, AudioOutPoint);
        InvalidateVisual();
    }

    public void SetProjectDuration(double duration, bool fitTimeline)
    {
        _viewport.SetContentDuration(duration, fitTimeline);
        Duration = _viewport.ContentDuration;
        ViewChanged?.Invoke();
        ZoomChanged?.Invoke(this, ZoomLevel);
        InvalidateVisual();
    }

    public void RestoreView(double viewStart, double viewDuration)
    {
        _viewport.Restore(viewStart, viewDuration);
        ViewChanged?.Invoke();
        ZoomChanged?.Invoke(this, ZoomLevel);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        ClampView();
        var width = TrackWidth;
        DrawRuler(context, width);

        context.FillRectangle(Brush("#27221B"), new Rect(LeftPadding, WatermarkTop, width, TrackHeight), 4);
        context.FillRectangle(Brush("#202328"), new Rect(LeftPadding, VideoTop, width, TrackHeight), 4);
        context.FillRectangle(Brush("#1C221F"), new Rect(LeftPadding, AudioTop, width, TrackHeight), 4);
        context.FillRectangle(Brush("#1C221F"), new Rect(LeftPadding, Audio2Top, width, TrackHeight), 4);

        if (HasWatermark)
        {
            var watermarkRect = new Rect(LeftPadding + 1, WatermarkTop + 3, Math.Max(1, width - 2), TrackHeight - 6);
            context.FillRectangle(Brush(WatermarkSelected ? "#816A2D" : "#554720"), watermarkRect, 3);
            context.DrawRectangle(new Pen(Brush(WatermarkSelected ? "#F3C85B" : "#9A813B"), WatermarkSelected ? 2 : 1), watermarkRect, 3);
            DrawClipName(context, WatermarkName, watermarkRect);
        }

        for (var index = 0; index < _clips.Count; index++)
        {
            var clip = _clips[index];
            var selected = index == SelectedClipIndex;
            DrawClip(context, clip, index, selected);
        }
        for (var track = 1; track <= TimelineComposition.AudioTrackCount; track++)
        {
            if (!MutedAudioTracks.ElementAtOrDefault(track - 1)) continue;
            var lane = new Rect(LeftPadding, AudioRowTop(track), width, TrackHeight);
            context.FillRectangle(new SolidColorBrush(Color.Parse("#15171B"), 0.62), lane, 4);
            var label = new FormattedText("MUTED", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Inter", FontStyle.Normal, FontWeight.Bold), 10, Brush("#E06A64"));
            context.DrawText(label, new Point(LeftPadding + width - label.Width - 8, lane.Y + 4));
        }

        var playX = ToX(Position);
        if (playX >= LeftPadding && playX <= LeftPadding + width)
        {
            var playheadBrush = Brush("#F04F4A");
            context.DrawLine(new Pen(playheadBrush, 2), new Point(playX, 17), new Point(playX, Audio2Top + TrackHeight + 6));
            context.FillRectangle(playheadBrush, new Rect(playX - 5, 16, 10, 10), 2);
        }
    }

    private void DrawRuler(DrawingContext context, double width)
    {
        var rulerBounds = new Rect(LeftPadding, 0, width, WatermarkTop);
        context.FillRectangle(Brush("#171A20"), rulerBounds);
        using var clip = context.PushClip(rulerBounds);
        var layout = TimelineRuler.Create(ViewStart, ViewDuration, width);
        var majorPen = new Pen(Brush("#858C99"), 1);
        var minorPen = new Pen(Brush("#414854"), 1);
        foreach (var tick in layout.Ticks)
        {
            var x = ToX(tick.Seconds);
            context.DrawLine(tick.IsMajor ? majorPen : minorPen,
                new Point(x, tick.IsMajor ? 19 : 24), new Point(x, 29));
            if (!tick.IsMajor) continue;
            var label = new FormattedText(tick.Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Inter"), 10, Brush("#B9C0CC"));
            var labelX = Math.Clamp(x - label.Width / 2, LeftPadding, Math.Max(LeftPadding, LeftPadding + width - label.Width));
            context.DrawText(label, new Point(labelX, 2));
        }
        context.DrawLine(minorPen, new Point(LeftPadding, 30), new Point(LeftPadding + width, 30));
    }

    private void DrawSelection(DrawingContext context, double start, double end, double top, string fill, string stroke)
    {
        var left = Math.Clamp(ToX(start), LeftPadding, LeftPadding + TrackWidth);
        var right = Math.Clamp(ToX(end), LeftPadding, LeftPadding + TrackWidth);
        if (right <= left) return;
        var rect = new Rect(left, top + 3, right - left, TrackHeight - 6);
        context.FillRectangle(Brush(fill), rect, 3);
        context.DrawRectangle(new Pen(Brush(stroke), 1.5), rect, 3);
    }

    private void DrawClip(DrawingContext context, ProjectClip clip, int index, bool selected)
    {
        var left = Math.Clamp(ToX(clip.TimelineStart), LeftPadding, LeftPadding + TrackWidth);
        var right = Math.Clamp(ToX(clip.TimelineStart + clip.Duration), LeftPadding, LeftPadding + TrackWidth);
        if (right <= left) return;
        var video = new Rect(left + 1, VideoTop + 3, Math.Max(1, right - left - 2), TrackHeight - 6);
        var audio = new Rect(left + 1, AudioRowTop(clip.AudioTrack) + 3, Math.Max(1, right - left - 2), TrackHeight - 6);
        if (clip.HasVideo)
        {
            context.FillRectangle(Brush(selected ? "#39748B" : index % 2 == 0 ? "#294B59" : "#304E59"), video, 3);
            context.DrawRectangle(new Pen(Brush(selected ? "#79D5F0" : "#477A8D"), selected ? 2 : 1), video, 3);
            DrawClipName(context, clip.DisplayName, video);
        }
        if (clip.HasAudio)
        {
            context.FillRectangle(Brush(selected ? "#3E694C" : "#304D39"), audio, 3);
            context.DrawRectangle(new Pen(Brush(selected ? "#78D495" : "#4E7D5C"), selected ? 2 : 1), audio, 3);
            DrawClipWaveform(context, clip, audio);
            if (!clip.HasVideo) DrawClipName(context, clip.DisplayName, audio);
        }
    }

    private static void DrawClipName(DrawingContext context, string name, Rect clipBounds)
    {
        if (clipBounds.Width < 18) return;
        var text = new FormattedText(
            name,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface("Inter", FontStyle.Normal, FontWeight.SemiBold),
            11,
            Brushes.White);
        using (context.PushClip(new Rect(clipBounds.X + 5, clipBounds.Y, Math.Max(0, clipBounds.Width - 10), clipBounds.Height)))
            context.DrawText(text, new Point(clipBounds.X + 6, clipBounds.Y + 9));
    }

    private void DrawClipWaveform(DrawingContext context, ProjectClip clip, Rect track)
    {
        var waveform = clip.AudioAnalysis?.Waveform;
        if (waveform is null || waveform.Length == 0 || Duration <= 0) return;
        var pen = new Pen(Brush("#A0DFB4"), 1);
        var center = track.Center.Y;
        var startPixel = Math.Max((int)LeftPadding, (int)track.Left);
        var endPixel = Math.Min((int)(LeftPadding + TrackWidth), (int)track.Right);
        for (var pixel = startPixel; pixel < endPixel; pixel += 2)
        {
            var timelineTime = FromX(pixel);
            var videoPosition = clip.SourceIn + timelineTime - clip.TimelineStart;
            var sourceTime = AudioTiming.SourcePosition(videoPosition, clip.SourceIn, clip.AudioIn,
                clip.AudioLinked, clip.AudioShiftMilliseconds);
            if (sourceTime < AudioTiming.SourceStart(clip.AudioLinked, clip.AudioIn) ||
                sourceTime > AudioTiming.SourceEnd(clip.AudioLinked, clip.AudioOut, clip.Media.DurationSeconds)) continue;
            var index = Math.Clamp((int)(sourceTime / clip.Media.DurationSeconds * waveform.Length), 0, waveform.Length - 1);
            var amplitude = waveform[index] * (TrackHeight * 0.38);
            context.DrawLine(pen, new Point(pixel, center - amplitude), new Point(pixel, center + amplitude));
        }
    }

    private void DrawLegacyWaveform(DrawingContext context, Rect track)
    {
        if (_waveform.Length == 0 || Duration <= 0) return;
        var pen = new Pen(Brush("#8CD3A4"), 1);
        var center = track.Center.Y;
        var pixelCount = Math.Max(1, (int)TrackWidth);
        for (var pixel = 0; pixel < pixelCount; pixel += 2)
        {
            var time = ViewStart + pixel / TrackWidth * ViewDuration;
            var index = Math.Clamp((int)(time / Duration * _waveform.Length), 0, _waveform.Length - 1);
            var amplitude = _waveform[index] * (TrackHeight * 0.42);
            var x = LeftPadding + pixel;
            context.DrawLine(pen, new Point(x, center - amplitude), new Point(x, center + amplitude));
        }
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var point = e.GetPosition(this);
        var timelineValue = FromX(point.X);
        var rulerOrPlayheadHead = point.Y >= 0 && point.Y < WatermarkTop;
        if (rulerOrPlayheadHead)
        {
            _dragTarget = DragTarget.Position;
        }
        else
        {
            var watermarkRow = point.Y >= WatermarkTop - 4 && point.Y <= WatermarkTop + TrackHeight + 4;
            var videoRow = point.Y >= VideoTop - 4 && point.Y <= VideoTop + TrackHeight + 4;
            var audioRow = point.Y >= AudioTop - 4 && point.Y <= AudioTop + TrackHeight + 4;
            var audioTrack = AudioTrackAt(point.Y);
            var clipIndex = videoRow ? FindClip(timelineValue, 0) : audioTrack > 0 ? FindClip(timelineValue, audioTrack) : -1;
            if (watermarkRow)
            {
                _dragTarget = DragTarget.None;
                if (HasWatermark) WatermarkLayerSelected?.Invoke();
                return;
            }
            if (ActiveTool == TimelineTool.Blade && clipIndex >= 0 && (videoRow || !_clips[clipIndex].HasVideo))
            {
                _dragTarget = DragTarget.None;
                ClipSplitRequested?.Invoke(_clips[clipIndex], timelineValue);
                return;
            }
            if (clipIndex >= 0 && clipIndex != SelectedClipIndex)
            {
                SelectedClipIndex = clipIndex;
                ClipSelected?.Invoke(this, clipIndex);
            }

            if (clipIndex < 0)
            {
                _dragTarget = DragTarget.None;
            }
            else if (audioRow && _clips[clipIndex].HasVideo && !AudioLinked)
            {
                var inDistance = Math.Abs(point.X - ToX(AudioInPoint));
                var outDistance = Math.Abs(point.X - ToX(AudioOutPoint));
                _dragTarget = inDistance < 11 ? DragTarget.AudioIn : outDistance < 11 ? DragTarget.AudioOut : DragTarget.Clip;
            }
            else
            {
                var inDistance = Math.Abs(point.X - ToX(InPoint));
                var outDistance = Math.Abs(point.X - ToX(OutPoint));
                _dragTarget = (videoRow || !_clips[clipIndex].HasVideo) && inDistance < 11
                    ? DragTarget.VideoIn
                    : (videoRow || !_clips[clipIndex].HasVideo) && outDistance < 11
                        ? DragTarget.VideoOut
                        : DragTarget.Clip;
            }
        }
        if (SelectedClipIndex >= 0 && SelectedClipIndex < _clips.Count)
        {
            var clip = _clips[SelectedClipIndex];
            switch (_dragTarget)
            {
                case DragTarget.VideoIn:
                    _dragInitialTimelineValue = clip.TimelineStart;
                    _dragInitialSourceValue = clip.SourceIn;
                    break;
                case DragTarget.VideoOut:
                    _dragInitialTimelineValue = clip.TimelineStart + clip.Duration;
                    _dragInitialSourceValue = clip.SourceOut;
                    break;
                case DragTarget.AudioIn:
                    _dragInitialTimelineValue = clip.TimelineStart;
                    _dragInitialSourceValue = clip.AudioIn;
                    break;
                case DragTarget.AudioOut:
                    _dragInitialTimelineValue = clip.TimelineStart + clip.Duration;
                    _dragInitialSourceValue = clip.AudioOut;
                    break;
                case DragTarget.Clip:
                    _dragClip = clip;
                    _dragInitialTimelineValue = timelineValue;
                    _dragInitialClipStart = clip.TimelineStart;
                    break;
            }
        }
        if (_dragTarget != DragTarget.None)
        {
            _dragPlayhead = Position;
            e.Pointer.Capture(this);
            if (_dragTarget != DragTarget.Position) EditStarted?.Invoke();
            if (_dragTarget == DragTarget.Position)
            {
                _scrubPointerX = point.X;
                _scrubScrollClock.Restart();
                _scrubScrollTimer.Start();
                ApplyPointer(timelineValue);
            }
            e.Handled = true;
        }
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        var point = e.GetPosition(this);
        if (_dragTarget != DragTarget.None)
        {
            _scrubPointerX = point.X;
            _dragPointerTrack = AudioTrackAt(point.Y);
            ApplyPointer(FromX(point.X));
            return;
        }
        var onVideo = point.Y >= VideoTop - 4 && point.Y <= VideoTop + TrackHeight + 4;
        var hoveredTrack = AudioTrackAt(point.Y);
        var onAudio = hoveredTrack > 0;
        var hoveredIndex = onVideo ? FindClip(FromX(point.X), 0) : onAudio ? FindClip(FromX(point.X), hoveredTrack) : -1;
        var hoveredClip = hoveredIndex >= 0 ? _clips[hoveredIndex] : null;
        if (ActiveTool == TimelineTool.Blade)
        {
            var overVideoClip = hoveredClip is not null && (onVideo || !hoveredClip.HasVideo);
            Cursor = new Cursor(overVideoClip ? StandardCursorType.Cross : StandardCursorType.Arrow);
            return;
        }
        var nearClipEdge = hoveredClip is not null &&
                           (Math.Abs(point.X - ToX(hoveredClip.TimelineStart)) < 10 ||
                            Math.Abs(point.X - ToX(hoveredClip.TimelineStart + hoveredClip.Duration)) < 10);
        var nearVideoEdge = nearClipEdge && point.Y >= VideoTop - 4 && point.Y <= VideoTop + TrackHeight + 8;
        var nearAudioEdge = nearClipEdge && (hoveredClip is { AudioLinked: false } || hoveredClip is { HasVideo: false }) && onAudio;
        var overTrack = point.Y >= VideoTop - 4 && point.Y <= Audio2Top + TrackHeight + 4;
        var overClip = overTrack && hoveredClip is not null;
        Cursor = new Cursor(nearVideoEdge || nearAudioEdge
            ? StandardCursorType.SizeWestEast
            : overClip
                ? StandardCursorType.SizeAll
                : StandardCursorType.Hand);
    }

    private void ApplyPointer(double value)
    {
        const double minimumLength = 0.04;
        var tolerance = ViewDuration / TrackWidth * 8;
        if (_dragTarget is DragTarget.VideoIn or DragTarget.VideoOut or DragTarget.AudioIn or DragTarget.AudioOut)
        {
            var minimum = _dragTarget is DragTarget.VideoOut or DragTarget.AudioOut
                ? InPoint + minimumLength : 0;
            var maximum = _dragTarget is DragTarget.VideoIn or DragTarget.AudioIn
                ? OutPoint - minimumLength : Math.Max(Duration, ViewStart + ViewDuration);
            if (SelectedClipIndex >= 0 && SelectedClipIndex < _clips.Count)
            {
                var clip = _clips[SelectedClipIndex];
                var (previousEnd, nextStart) = TimelineComposition.NeighborBounds(_clips, clip);
                switch (_dragTarget)
                {
                    case DragTarget.VideoIn:
                        minimum = Math.Max(previousEnd, _dragInitialTimelineValue - _dragInitialSourceValue);
                        maximum = clip.TimelineStart + clip.Duration - 1 / Math.Max(1, clip.Media.FramesPerSecond);
                        break;
                    case DragTarget.VideoOut:
                        minimum = clip.TimelineStart + 1 / Math.Max(1, clip.Media.FramesPerSecond);
                        maximum = Math.Min(nextStart, _dragInitialTimelineValue + clip.Media.DurationSeconds - _dragInitialSourceValue);
                        break;
                    case DragTarget.AudioIn:
                        minimum = Math.Max(0, _dragInitialTimelineValue - _dragInitialSourceValue);
                        maximum = _dragInitialTimelineValue + clip.AudioOut - minimumLength - _dragInitialSourceValue;
                        break;
                    case DragTarget.AudioOut:
                        minimum = _dragInitialTimelineValue + clip.AudioIn + minimumLength - _dragInitialSourceValue;
                        maximum = _dragInitialTimelineValue + clip.Media.DurationSeconds - _dragInitialSourceValue;
                        break;
                }
            }
            value = TimelineSnapping.SnapEdge(value, _dragPlayhead, tolerance, minimum, Math.Max(minimum, maximum), SnappingEnabled);
        }
        switch (_dragTarget)
        {
            case DragTarget.VideoIn:
                InPoint = Math.Clamp(value, 0, Math.Max(0, OutPoint - minimumLength));
                var sourceIn = _clips.Count > 0 ? _dragInitialSourceValue + value - _dragInitialTimelineValue : InPoint;
                InPointChanged?.Invoke(this, sourceIn);
                break;
            case DragTarget.VideoOut:
                OutPoint = Math.Clamp(value, InPoint + minimumLength, Math.Max(Duration, ViewStart + ViewDuration));
                var sourceOut = _clips.Count > 0 ? _dragInitialSourceValue + value - _dragInitialTimelineValue : OutPoint;
                OutPointChanged?.Invoke(this, sourceOut);
                break;
            case DragTarget.AudioIn:
                AudioInPoint = Math.Clamp(value, 0, Math.Max(0, AudioOutPoint - minimumLength));
                AudioInPointChanged?.Invoke(this,
                    _clips.Count > 0 ? _dragInitialSourceValue + value - _dragInitialTimelineValue : AudioInPoint);
                break;
            case DragTarget.AudioOut:
                AudioOutPoint = Math.Clamp(value, AudioInPoint + minimumLength, Math.Max(Duration, ViewStart + ViewDuration));
                AudioOutPointChanged?.Invoke(this,
                    _clips.Count > 0 ? _dragInitialSourceValue + value - _dragInitialTimelineValue : AudioOutPoint);
                break;
            case DragTarget.Position:
                Position = TimelineSnapping.SnapPosition(value, _clips, tolerance, ScrollDuration, SnappingEnabled);
                PositionChanged?.Invoke(this, Position);
                break;
            case DragTarget.Clip when _dragClip is not null:
                var newStart = Math.Max(0, _dragInitialClipStart + value - _dragInitialTimelineValue);
                // Audio-only clips follow the pointer between A1 and A2 when the other lane is free there.
                if (!_dragClip.HasVideo && _dragPointerTrack > 0 && _dragPointerTrack != _dragClip.AudioTrack &&
                    TimelineComposition.IsAudioRangeFree(_clips, _dragPointerTrack, newStart, newStart + _dragClip.Duration, _dragClip))
                {
                    _dragClip.AudioTrack = _dragPointerTrack;
                    ClipTrackChanged?.Invoke(_dragClip);
                }
                var slot = TimelineComposition.NearestFreeSlot(_clips, _dragClip, newStart);
                newStart = TimelineSnapping.SnapMove(slot.Start, _dragClip.Duration, _dragPlayhead, tolerance,
                    slot.Minimum, slot.Maximum, SnappingEnabled);
                ClipMoved?.Invoke(_dragClip, newStart);
                break;
        }
        InvalidateVisual();
    }

    private void OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (Duration <= 0) return;
        var pointerX = Math.Clamp(e.GetPosition(this).X, LeftPadding, LeftPadding + TrackWidth);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            var anchorRatio = (pointerX - LeftPadding) / TrackWidth;
            var factor = Math.Pow(1.28, e.Delta.Y);
            _viewport.ZoomAt(factor, anchorRatio);
            ZoomChanged?.Invoke(this, ZoomLevel);
        }
        else
        {
            _viewport.ScrollTo(ViewStart + (e.Delta.X != 0 ? e.Delta.X : -e.Delta.Y) * ViewDuration * 0.12);
        }
        ViewChanged?.Invoke();
        e.Handled = true;
        InvalidateVisual();
    }

    private double TrackWidth => Math.Max(1, Bounds.Width - LeftPadding - RightPadding);
    private double ViewDuration => _viewport.VisibleDuration;
    private double ToX(double seconds) => LeftPadding + (seconds - ViewStart) / Math.Max(0.001, ViewDuration) * TrackWidth;
    private double FromX(double x) => _viewport.TimeAtPixel(x, LeftPadding, TrackWidth);
    public double GetTimelinePosition(double x) => FromX(x);

    // Lane 0 is V1; lanes 1 and 2 are the audio tracks.
    private int FindClip(double timelinePosition, int lane)
    {
        for (var i = 0; i < _clips.Count; i++)
        {
            var clip = _clips[i];
            var onLane = lane == 0 ? clip.HasVideo : clip.HasAudio && clip.AudioTrack == lane;
            if (onLane && timelinePosition >= clip.TimelineStart && timelinePosition <= clip.TimelineStart + clip.Duration) return i;
        }
        return -1;
    }

    // Audio track under a vertical position, or 0 when it is not over A1/A2.
    public int AudioTrackAt(double y)
    {
        for (var track = 1; track <= TimelineComposition.AudioTrackCount; track++)
            if (y >= AudioRowTop(track) - 4 && y <= AudioRowTop(track) + TrackHeight + 4) return track;
        return 0;
    }

    private static double AudioRowTop(int track) => track == 2 ? Audio2Top : AudioTop;

    public void ScrollTo(double viewStart)
    {
        _viewport.ScrollTo(viewStart);
        ViewChanged?.Invoke();
        InvalidateVisual();
    }

    private void ClampView() => _viewport.Clamp();
    private static SolidColorBrush Brush(string color) => new(Color.Parse(color));
}
