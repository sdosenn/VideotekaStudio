using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Controls;

public sealed class ThumbnailComposerControl : Control
{
    private bool _dragging;
    private Point _pointerStart;
    private double _startOffsetX;
    private double _startOffsetY;
    private int _draggedSplit = -1;
    private const double SplitGrabPixels = 10;

    public IReadOnlyList<ProjectScreenshot> Screenshots { get; set; } = [];
    public Bitmap? DividerImage { get; set; }
    public double DividerScale { get; set; } = 1;
    public Bitmap? BottomWatermarkImage { get; set; }
    public ThumbnailWatermarkLayout BottomWatermarkLayout { get; set; } = new();
    public int SelectedIndex { get; private set; }
    // Split centres as fractions of the width (ThumbnailLayout.Splits); dragging a split line moves it.
    public double[]? Splits { get; set; }
    public event EventHandler? SplitsChanged;
    public event EventHandler<int>? SelectionChanged;
    public event EventHandler? ZoomChanged;

    public ThumbnailComposerControl()
    {
        Cursor = new Cursor(StandardCursorType.Hand);
        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerWheelChanged += OnPointerWheelChanged;
        PointerReleased += (_, e) =>
        {
            if (_draggedSplit >= 0) SplitsChanged?.Invoke(this, EventArgs.Empty);
            _draggedSplit = -1;
            _dragging = false;
            e.Pointer.Capture(null);
        };
    }

    public void ResetSelectedPosition()
    {
        if (SelectedIndex < 0 || SelectedIndex >= Screenshots.Count) return;
        Screenshots[SelectedIndex].OffsetX = 0;
        Screenshots[SelectedIndex].OffsetY = 0;
        Screenshots[SelectedIndex].Zoom = 1;
        ZoomChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    public void SetSelectedZoom(double zoom)
    {
        if (SelectedIndex < 0 || SelectedIndex >= Screenshots.Count) return;
        Screenshots[SelectedIndex].Zoom = Math.Clamp(zoom, 0.1, 3);
        ZoomChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    public void SelectImage(int index)
    {
        if (Screenshots.Count == 0) return;
        SelectedIndex = Math.Clamp(index, 0, Screenshots.Count - 1);
        SelectionChanged?.Invoke(this, SelectedIndex);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var canvas = CanvasRect();
        context.FillRectangle(Brushes.Black, canvas);
        if (Screenshots.Count == 0) return;

        for (var index = 0; index < Screenshots.Count; index++)
        {
            var screenshot = Screenshots[index];
            if (screenshot.Thumbnail is null) continue;
            var polygon = ScreenPolygon(index, canvas);
            using (context.PushGeometryClip(CreateGeometry(polygon)))
            {
                context.DrawImage(screenshot.Thumbnail, new Rect(screenshot.Thumbnail.Size),
                    ImageRect(screenshot, index, canvas));
            }
            if (index == SelectedIndex && DividerImage is null)
                context.DrawGeometry(null, new Pen(new SolidColorBrush(Color.Parse("#F3C85B")), 2), CreateGeometry(polygon));
        }

        DrawDividerImages(context, canvas);
        if (DividerImage is null)
            for (var divider = 0; divider < Screenshots.Count - 1; divider++)
                context.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#AAFFFFFF")), 2),
                    new Point(canvas.X + ThumbnailLayout.DividerX(divider, Screenshots.Count, 0, canvas.Width, canvas.Height, Splits), canvas.Top),
                    new Point(canvas.X + ThumbnailLayout.DividerX(divider, Screenshots.Count, canvas.Height, canvas.Width, canvas.Height, Splits), canvas.Bottom));
        DrawBottomWatermark(context, canvas);
        context.DrawRectangle(new Pen(new SolidColorBrush(Color.Parse("#3B4049")), 1), canvas);
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (Screenshots.Count == 0) return;
        var canvas = CanvasRect();
        var point = e.GetPosition(this);
        if (!canvas.Contains(point)) return;
        if (HitTestSplit(point, canvas) is >= 0 and var split)
        {
            _draggedSplit = split;
            e.Pointer.Capture(this);
            return;
        }
        SelectImage(HitTestRegion(point, canvas));
        _pointerStart = point;
        _startOffsetX = Screenshots[SelectedIndex].OffsetX;
        _startOffsetY = Screenshots[SelectedIndex].OffsetY;
        _dragging = true;
        e.Pointer.Capture(this);
        InvalidateVisual();
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        var canvasNow = CanvasRect();
        var point = e.GetPosition(this);
        if (_draggedSplit >= 0)
        {
            // The split line is slanted: take its centre position from the pointer's height.
            var centre = point.X - canvasNow.X - ThumbnailLayout.DividerSlope * (canvasNow.Height / 2 - (point.Y - canvasNow.Y));
            Splits = ThumbnailLayout.MoveSplit(Splits, Screenshots.Count, _draggedSplit, centre / Math.Max(1, canvasNow.Width));
            InvalidateVisual();
            return;
        }
        if (!_dragging)
        {
            Cursor = new Cursor(HitTestSplit(point, canvasNow) >= 0 ? StandardCursorType.SizeWestEast : StandardCursorType.Hand);
            return;
        }
        if (SelectedIndex < 0 || SelectedIndex >= Screenshots.Count) return;
        var canvas = CanvasRect();
        var screenshot = Screenshots[SelectedIndex];
        if (screenshot.Thumbnail is null) return;
        var imageRect = ImageRect(screenshot, SelectedIndex, canvas, useOffsets: false);
        var region = ScreenRegionBounds(SelectedIndex, canvas);
        var horizontalTravel = Math.Abs(imageRect.Width - region.Width) / 2;
        var verticalTravel = Math.Abs(imageRect.Height - region.Height) / 2;
        var delta = e.GetPosition(this) - _pointerStart;
        if (horizontalTravel > 0.01)
            screenshot.OffsetX = Math.Clamp(_startOffsetX + delta.X / horizontalTravel, -1, 1);
        if (verticalTravel > 0.01)
            screenshot.OffsetY = Math.Clamp(_startOffsetY + delta.Y / verticalTravel, -1, 1);
        InvalidateVisual();
    }

    private void OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (Screenshots.Count == 0) return;
        var canvas = CanvasRect();
        var point = e.GetPosition(this);
        if (!canvas.Contains(point)) return;
        SelectImage(HitTestRegion(point, canvas));
        var screenshot = Screenshots[SelectedIndex];
        SetSelectedZoom(screenshot.Zoom + Math.Sign(e.Delta.Y) * 0.1);
        e.Handled = true;
    }

    private Rect CanvasRect()
    {
        const double aspect = 16d / 9;
        var boundsAspect = Bounds.Width / Math.Max(1, Bounds.Height);
        if (boundsAspect > aspect)
        {
            var width = Bounds.Height * aspect;
            return new Rect((Bounds.Width - width) / 2, 0, width, Bounds.Height);
        }
        var height = Bounds.Width / aspect;
        return new Rect(0, (Bounds.Height - height) / 2, Bounds.Width, height);
    }

    private Rect ImageRect(ProjectScreenshot screenshot, int index, Rect canvas, bool useOffsets = true)
    {
        var image = screenshot.Thumbnail!;
        var region = ScreenRegionBounds(index, canvas);
        var scale = Math.Max(region.Width / Math.Max(1, image.Size.Width),
            region.Height / Math.Max(1, image.Size.Height)) * Math.Clamp(screenshot.Zoom, 0.1, 3);
        var width = image.Size.Width * scale;
        var height = image.Size.Height * scale;
        var offsetX = useOffsets ? screenshot.OffsetX * Math.Abs(width - region.Width) / 2 : 0;
        var offsetY = useOffsets ? screenshot.OffsetY * Math.Abs(height - region.Height) / 2 : 0;
        return new Rect(region.Center.X - width / 2 + offsetX, region.Center.Y - height / 2 + offsetY, width, height);
    }

    private int HitTestRegion(Point point, Rect canvas)
    {
        if (Screenshots.Count <= 1) return 0;
        var localY = (point.Y - canvas.Y) / canvas.Height * 1080;
        var localX = (point.X - canvas.X) / canvas.Width * 1920;
        for (var divider = 0; divider < Screenshots.Count - 1; divider++)
            if (localX < ThumbnailLayout.DividerX(divider, Screenshots.Count, localY, 1920, 1080, Splits)) return divider;
        return Screenshots.Count - 1;
    }

    private int HitTestSplit(Point point, Rect canvas)
    {
        for (var divider = 0; divider < Screenshots.Count - 1; divider++)
        {
            var x = canvas.X + ThumbnailLayout.DividerX(divider, Screenshots.Count, point.Y - canvas.Y, canvas.Width, canvas.Height, Splits);
            if (Math.Abs(point.X - x) <= SplitGrabPixels) return divider;
        }
        return -1;
    }

    private Rect ScreenRegionBounds(int index, Rect canvas)
    {
        var region = ThumbnailLayout.RegionBounds(index, Screenshots.Count, canvas.Width, canvas.Height, Splits);
        return region.Translate(canvas.Position);
    }

    private Point[] ScreenPolygon(int index, Rect canvas) =>
        ThumbnailLayout.RegionPolygon(index, Screenshots.Count, canvas.Width, canvas.Height, Splits)
            .Select(point => point + canvas.Position)
            .ToArray();

    private void DrawDividerImages(DrawingContext context, Rect canvas)
    {
        if (DividerImage is null || Screenshots.Count < 2) return;
        var horizontalImage = DividerImage.Size.Width >= DividerImage.Size.Height;
        var edgeTrim = ThumbnailLayout.DividerEdgeTrim(DividerImage.PixelSize.Width,
            DividerImage.PixelSize.Height);
        var sourceRect = horizontalImage
            ? new Rect(0, edgeTrim, DividerImage.Size.Width, DividerImage.Size.Height - edgeTrim * 2)
            : new Rect(edgeTrim, 0, DividerImage.Size.Width - edgeTrim * 2, DividerImage.Size.Height);
        var longAxis = horizontalImage ? sourceRect.Width : sourceRect.Height;
        var scale = ThumbnailLayout.DividerLength(canvas.Height) * Math.Clamp(DividerScale, 0.5, 1.5) /
            Math.Max(1, longAxis);
        var size = new Size(sourceRect.Width * scale, sourceRect.Height * scale);
        var angle = ThumbnailLayout.DividerAngleRadians(horizontalImage);
        using var clip = context.PushClip(canvas);
        for (var divider = 0; divider < Screenshots.Count - 1; divider++)
        {
            var x = canvas.X + ThumbnailLayout.DividerCenterX(divider, Screenshots.Count,
                canvas.Width, canvas.Height, Splits);
            var center = new Point(x, canvas.Center.Y);
            using (context.PushTransform(Matrix.CreateRotation(angle, center)))
            {
                context.DrawImage(DividerImage, sourceRect,
                    new Rect(center.X - size.Width / 2, center.Y - size.Height / 2, size.Width, size.Height));
            }
        }
    }

    private void DrawBottomWatermark(DrawingContext context, Rect canvas)
    {
        if (!BottomWatermarkLayout.Enabled || BottomWatermarkImage is null) return;
        var image = BottomWatermarkImage;
        var crop = BottomWatermarkLayout.CropPixels(image.PixelSize.Width, image.PixelSize.Height);
        var sourceScaleX = image.Size.Width / Math.Max(1, image.PixelSize.Width);
        var sourceScaleY = image.Size.Height / Math.Max(1, image.PixelSize.Height);
        var source = new Rect(crop.Left * sourceScaleX, crop.Top * sourceScaleY,
            crop.Width * sourceScaleX, crop.Height * sourceScaleY);
        var height = BottomWatermarkLayout.TargetHeight(canvas.Width, canvas.Height, crop.Width, crop.Height);
        var top = canvas.Top + BottomWatermarkLayout.TargetTop(canvas.Height, height);
        using (context.PushClip(canvas))
            context.DrawImage(image, source, new Rect(canvas.Left, top, canvas.Width, height));
    }

    private static StreamGeometry CreateGeometry(IReadOnlyList<Point> points)
    {
        var geometry = new StreamGeometry();
        using var context = geometry.Open();
        context.BeginFigure(points[0], true);
        for (var index = 1; index < points.Count; index++) context.LineTo(points[index]);
        context.EndFigure(true);
        return geometry;
    }
}
