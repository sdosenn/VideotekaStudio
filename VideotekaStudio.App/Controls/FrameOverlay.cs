using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace VideotekaStudio.App.Controls;

public sealed record FrameChangedEventArgs(double Left, double Top, double Width, double Height);

public sealed class FrameOverlay : Control
{
    internal enum DragMode { None, Move, TopLeft, TopRight, BottomLeft, BottomRight, Left, Right, Top, Bottom }

    private DragMode _dragMode;
    private Point _pointerStart;
    private Rect _frameStart;
    private StandardCursorType _cursorType = StandardCursorType.SizeAll;

    public int SourceWidth { get; set; } = 16;
    public int SourceHeight { get; set; } = 9;
    public double CropLeft { get; private set; }
    public double CropTop { get; private set; }
    public double CropWidth { get; private set; } = 1;
    public double CropHeight { get; private set; } = 1;

    public event EventHandler<FrameChangedEventArgs>? FrameChanged;

    public FrameOverlay()
    {
        Cursor = new Cursor(StandardCursorType.SizeAll);
        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += (_, e) =>
        {
            _dragMode = DragMode.None;
            e.Pointer.Capture(null);
            UpdateCursor(HitTestFrame(e.GetPosition(this), FrameRect(ContentRect())));
        };
        PointerCaptureLost += (_, _) => _dragMode = DragMode.None;
        PointerExited += (_, _) => { if (_dragMode == DragMode.None) UpdateCursor(DragMode.None); };
        DoubleTapped += (_, _) => SetFrame(0, 0, 1, 1, notify: true);
    }

    public void SetFrame(double left, double top, double width, double height, bool notify = false)
    {
        CropWidth = Math.Clamp(width, 0.05, 1);
        CropHeight = Math.Clamp(height, 0.05, 1);
        CropLeft = Math.Clamp(left, 0, 1 - CropWidth);
        CropTop = Math.Clamp(top, 0, 1 - CropHeight);
        InvalidateVisual();
        if (notify) FrameChanged?.Invoke(this, new FrameChangedEventArgs(CropLeft, CropTop, CropWidth, CropHeight));
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var content = ContentRect();
        var frame = FrameRect(content);
        var shade = new SolidColorBrush(Color.FromArgb(90, 0, 0, 0));
        context.FillRectangle(shade, new Rect(content.Left, content.Top, content.Width, Math.Max(0, frame.Top - content.Top)));
        context.FillRectangle(shade, new Rect(content.Left, frame.Bottom, content.Width, Math.Max(0, content.Bottom - frame.Bottom)));
        context.FillRectangle(shade, new Rect(content.Left, frame.Top, Math.Max(0, frame.Left - content.Left), frame.Height));
        context.FillRectangle(shade, new Rect(frame.Right, frame.Top, Math.Max(0, content.Right - frame.Right), frame.Height));
        var green = new SolidColorBrush(Color.Parse("#55E77B"));
        context.DrawRectangle(new Pen(Brushes.Black, 5), frame);
        context.DrawRectangle(new Pen(green, 3), frame);
        context.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#55E77B88")), 1),
            new Point(frame.Left + frame.Width / 3, frame.Top), new Point(frame.Left + frame.Width / 3, frame.Bottom));
        context.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#55E77B88")), 1),
            new Point(frame.Left + frame.Width * 2 / 3, frame.Top), new Point(frame.Left + frame.Width * 2 / 3, frame.Bottom));
        context.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#55E77B88")), 1),
            new Point(frame.Left, frame.Top + frame.Height / 3), new Point(frame.Right, frame.Top + frame.Height / 3));
        context.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#55E77B88")), 1),
            new Point(frame.Left, frame.Top + frame.Height * 2 / 3), new Point(frame.Right, frame.Top + frame.Height * 2 / 3));
        DrawHandle(context, frame.TopLeft, green);
        DrawHandle(context, frame.TopRight, green);
        DrawHandle(context, frame.BottomLeft, green);
        DrawHandle(context, frame.BottomRight, green);
        DrawHandle(context, new Point(frame.Center.X, frame.Top), green);
        DrawHandle(context, new Point(frame.Center.X, frame.Bottom), green);
        DrawHandle(context, new Point(frame.Left, frame.Center.Y), green);
        DrawHandle(context, new Point(frame.Right, frame.Center.Y), green);
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var point = e.GetPosition(this);
        var frame = FrameRect(ContentRect());
        _dragMode = HitTestFrame(point, frame);
        if (_dragMode == DragMode.None) return;
        _pointerStart = point;
        _frameStart = new Rect(CropLeft, CropTop, CropWidth, CropHeight);
        UpdateCursor(_dragMode);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragMode == DragMode.None)
        {
            UpdateCursor(HitTestFrame(e.GetPosition(this), FrameRect(ContentRect())));
            return;
        }
        var content = ContentRect();
        var delta = e.GetPosition(this) - _pointerStart;
        var dx = delta.X / Math.Max(1, content.Width);
        var dy = delta.Y / Math.Max(1, content.Height);
        var frame = ResizeFrame(_frameStart, _dragMode, dx, dy);
        SetFrame(frame.Left, frame.Top, frame.Width, frame.Height, notify: true);
        e.Handled = true;
    }

    internal static Rect ResizeFrame(Rect start, DragMode mode, double dx, double dy)
    {
        var left = start.X;
        var top = start.Y;
        var right = start.Right;
        var bottom = start.Bottom;
        switch (mode)
        {
            case DragMode.Move:
                left += dx; right += dx; top += dy; bottom += dy;
                var width = Math.Clamp(right - left, 0.05, 1);
                var height = Math.Clamp(bottom - top, 0.05, 1);
                left = Math.Clamp(left, 0, Math.Max(0, 1 - width));
                top = Math.Clamp(top, 0, Math.Max(0, 1 - height));
                right = left + width;
                bottom = top + height;
                break;
            case DragMode.TopLeft: left += dx; top += dy; break;
            case DragMode.TopRight: right += dx; top += dy; break;
            case DragMode.BottomLeft: left += dx; bottom += dy; break;
            case DragMode.BottomRight: right += dx; bottom += dy; break;
            case DragMode.Left: left += dx; break;
            case DragMode.Right: right += dx; break;
            case DragMode.Top: top += dy; break;
            case DragMode.Bottom: bottom += dy; break;
        }
        left = Math.Clamp(left, 0, 0.95);
        top = Math.Clamp(top, 0, 0.95);
        right = Math.Clamp(right, 0.05, 1);
        bottom = Math.Clamp(bottom, 0.05, 1);
        if (right - left < 0.05)
        {
            if (mode is DragMode.TopLeft or DragMode.BottomLeft or DragMode.Left) left = right - 0.05;
            else right = left + 0.05;
        }
        if (bottom - top < 0.05)
        {
            if (mode is DragMode.TopLeft or DragMode.TopRight or DragMode.Top) top = bottom - 0.05;
            else bottom = top + 0.05;
        }
        return new Rect(left, top, right - left, bottom - top);
    }

    internal static DragMode HitTestFrame(Point point, Rect frame)
    {
        // Screen-space targets stay easy to grab at every source resolution.
        var corner = new[] { (frame.TopLeft, DragMode.TopLeft), (frame.TopRight, DragMode.TopRight),
            (frame.BottomLeft, DragMode.BottomLeft), (frame.BottomRight, DragMode.BottomRight) }
            .OrderBy(item => Math.Pow(point.X - item.Item1.X, 2) + Math.Pow(point.Y - item.Item1.Y, 2)).First();
        if (Math.Abs(point.X - corner.Item1.X) <= 28 && Math.Abs(point.Y - corner.Item1.Y) <= 28)
            return corner.Item2;
        if (point.Y >= frame.Top && point.Y <= frame.Bottom)
        {
            if (Math.Abs(point.X - frame.Left) <= 20) return DragMode.Left;
            if (Math.Abs(point.X - frame.Right) <= 20) return DragMode.Right;
        }
        if (point.X >= frame.Left && point.X <= frame.Right)
        {
            if (Math.Abs(point.Y - frame.Top) <= 20) return DragMode.Top;
            if (Math.Abs(point.Y - frame.Bottom) <= 20) return DragMode.Bottom;
        }
        return frame.Contains(point) ? DragMode.Move : DragMode.None;
    }

    private void UpdateCursor(DragMode mode)
    {
        var type = mode switch
        {
            DragMode.TopLeft or DragMode.BottomRight => StandardCursorType.TopLeftCorner,
            DragMode.TopRight or DragMode.BottomLeft => StandardCursorType.TopRightCorner,
            DragMode.Left or DragMode.Right => StandardCursorType.SizeWestEast,
            DragMode.Top or DragMode.Bottom => StandardCursorType.SizeNorthSouth,
            DragMode.Move => StandardCursorType.SizeAll,
            _ => StandardCursorType.Arrow
        };
        if (_cursorType == type) return;
        _cursorType = type;
        Cursor = new Cursor(type);
    }

    private Rect ContentRect() => PreviewLayout.SourceRect(Bounds.Size, SourceWidth, SourceHeight);

    private Rect FrameRect(Rect content) => new(
        content.X + CropLeft * content.Width,
        content.Y + CropTop * content.Height,
        CropWidth * content.Width,
        CropHeight * content.Height);

    private static void DrawHandle(DrawingContext context, Point point, IBrush brush, double width = 32, double height = 32)
    {
        var rect = new Rect(point.X - width / 2, point.Y - height / 2, width, height);
        context.DrawRectangle(brush, new Pen(Brushes.Black, 2), rect, 2, 2);
    }
}
