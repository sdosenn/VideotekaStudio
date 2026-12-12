using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace VideotekaStudio.App.Controls;

public sealed record WatermarkChangedEventArgs(double CenterX, double CenterY, double Width);

public sealed class WatermarkOverlay : Control
{
    private enum DragMode { None, Move, Resize }

    private DragMode _dragMode;
    private Point _pointerStart;
    private double _startCenterX;
    private double _startCenterY;

    public Bitmap? Image { get; private set; }
    public int SourceWidth { get; set; } = 16;
    public int SourceHeight { get; set; } = 9;
    public int OutputWidth { get; set; } = 1440;
    public int OutputHeight { get; set; } = 1080;
    public double FrameLeft { get; private set; }
    public double FrameTop { get; private set; }
    public double FrameWidth { get; private set; } = 1;
    public double FrameHeight { get; private set; } = 1;
    public double CenterX { get; private set; } = 0.5;
    public double CenterY { get; private set; } = 0.5;
    public double WatermarkWidth { get; private set; } = 0.3;
    public double RotationDegrees { get; private set; }
    public bool IsSelected { get; set; }

    public event EventHandler<WatermarkChangedEventArgs>? WatermarkChanged;

    public WatermarkOverlay()
    {
        Cursor = new Cursor(StandardCursorType.SizeAll);
        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += (_, e) =>
        {
            _dragMode = DragMode.None;
            e.Pointer.Capture(null);
        };
    }

    public void SetWatermark(Bitmap? image, double centerX, double centerY, double width, double rotationDegrees)
    {
        Image = image;
        CenterX = Math.Clamp(centerX, -1, 2);
        CenterY = Math.Clamp(centerY, -1, 2);
        WatermarkWidth = Math.Clamp(width, 0.02, 2);
        RotationDegrees = Math.Clamp(rotationDegrees, -3600, 3600);
        InvalidateVisual();
    }

    public void ClearWatermark()
    {
        Image = null;
        InvalidateVisual();
    }

    public void SetFrame(double left, double top, double width, double height)
    {
        FrameWidth = Math.Clamp(width, 0.05, 1);
        FrameHeight = Math.Clamp(height, 0.05, 1);
        FrameLeft = Math.Clamp(left, 0, 1 - FrameWidth);
        FrameTop = Math.Clamp(top, 0, 1 - FrameHeight);
        InvalidateVisual();
    }

    public void SetRotation(double degrees)
    {
        RotationDegrees = Math.Clamp(degrees, -3600, 3600);
        InvalidateVisual();
    }

    public void SetWidth(double width, bool notify)
    {
        WatermarkWidth = Math.Clamp(width, 0.02, 2);
        InvalidateVisual();
        if (notify) WatermarkChanged?.Invoke(this, new WatermarkChangedEventArgs(CenterX, CenterY, WatermarkWidth));
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Image is null) return;
        var frame = FrameRect();
        var imageRect = OutputImageRect();
        var center = imageRect.Center;
        var outputToScreen = OutputToScreen(frame);
        var transform = Matrix.CreateRotation(RotationDegrees * Math.PI / 180, center) * outputToScreen;
        using (context.PushClip(frame))
        using (context.PushTransform(transform))
        {
            context.DrawImage(Image, new Rect(Image.Size), imageRect);
            if (IsSelected)
            {
                var accent = new SolidColorBrush(Color.Parse("#F3C85B"));
                var outputPenWidth = 2 / Math.Max(0.001, frame.Width / Math.Max(1, OutputWidth));
                context.DrawRectangle(new Pen(accent, outputPenWidth), imageRect);
                DrawHandle(context, imageRect.TopLeft, accent, outputPenWidth * 2.5);
                DrawHandle(context, imageRect.TopRight, accent, outputPenWidth * 2.5);
                DrawHandle(context, imageRect.BottomLeft, accent, outputPenWidth * 2.5);
                DrawHandle(context, imageRect.BottomRight, accent, outputPenWidth * 2.5);
            }
        }
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!IsSelected || Image is null) return;
        var frame = FrameRect();
        var imageRect = OutputImageRect();
        var point = ScreenToUnrotatedOutput(e.GetPosition(this), frame, imageRect.Center);
        var hitRadius = 12 / Math.Max(0.001, frame.Width / Math.Max(1, OutputWidth));
        var nearCorner = Near(point, imageRect.TopLeft, hitRadius) || Near(point, imageRect.TopRight, hitRadius) ||
                         Near(point, imageRect.BottomLeft, hitRadius) || Near(point, imageRect.BottomRight, hitRadius);
        _dragMode = nearCorner ? DragMode.Resize : imageRect.Contains(point) ? DragMode.Move : DragMode.None;
        if (_dragMode == DragMode.None) return;
        _pointerStart = e.GetPosition(this);
        _startCenterX = CenterX;
        _startCenterY = CenterY;
        e.Pointer.Capture(this);
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragMode == DragMode.None || Image is null) return;
        var frame = FrameRect();
        var point = e.GetPosition(this);
        if (_dragMode == DragMode.Move)
        {
            var delta = point - _pointerStart;
            CenterX = Math.Clamp(_startCenterX + delta.X / Math.Max(1, frame.Width), -1, 2);
            CenterY = Math.Clamp(_startCenterY + delta.Y / Math.Max(1, frame.Height), -1, 2);
        }
        else
        {
            var imageRect = OutputImageRect();
            var localPoint = ScreenToUnrotatedOutput(point, frame, imageRect.Center);
            var halfWidth = Math.Abs(localPoint.X - imageRect.Center.X);
            SetWidth(halfWidth * 2 / Math.Max(1, OutputWidth), notify: false);
        }
        InvalidateVisual();
        WatermarkChanged?.Invoke(this, new WatermarkChangedEventArgs(CenterX, CenterY, WatermarkWidth));
    }

    private Rect ContentRect() => PreviewLayout.SourceRect(Bounds.Size, SourceWidth, SourceHeight);

    private Rect FrameRect()
    {
        var content = ContentRect();
        return new Rect(
            content.X + FrameLeft * content.Width,
            content.Y + FrameTop * content.Height,
            FrameWidth * content.Width,
            FrameHeight * content.Height);
    }

    private Rect OutputImageRect()
    {
        var width = WatermarkWidth * OutputWidth;
        var aspect = Image?.PixelSize.Width / (double)Math.Max(1, Image?.PixelSize.Height ?? 1) ?? 1;
        var height = width / Math.Max(0.001, aspect);
        var center = new Point(CenterX * OutputWidth, CenterY * OutputHeight);
        return new Rect(center.X - width / 2, center.Y - height / 2, width, height);
    }

    private Matrix OutputToScreen(Rect frame) =>
        Matrix.CreateScale(frame.Width / Math.Max(1, OutputWidth), frame.Height / Math.Max(1, OutputHeight)) *
        Matrix.CreateTranslation(frame.X, frame.Y);

    private Point ScreenToUnrotatedOutput(Point point, Rect frame, Point center)
    {
        var matrix = OutputToScreen(frame);
        if (!matrix.TryInvert(out var inverse)) return point;
        var outputPoint = inverse.Transform(point);
        return Matrix.CreateRotation(-RotationDegrees * Math.PI / 180, center).Transform(outputPoint);
    }

    private static bool Near(Point left, Point right, double radius) =>
        Math.Abs(left.X - right.X) <= radius && Math.Abs(left.Y - right.Y) <= radius;

    private static void DrawHandle(DrawingContext context, Point point, IBrush brush, double radius) =>
        context.FillRectangle(brush, new Rect(point.X - radius, point.Y - radius, radius * 2, radius * 2), (float)(radius / 2));
}
