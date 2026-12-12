using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Controls;

// Draws and edits the selected censor box over the source picture: drag outside the box to draw a new one,
// drag inside to move it, drag an edge or corner to resize. Coordinates are fractions of the picture.
public sealed class CensorOverlay : Control
{
    private FrameOverlay.DragMode _dragMode;
    private bool _drawing;
    private Point _pointerStart;
    private Rect _boxStart;

    public int SourceWidth { get; set; } = 16;
    public int SourceHeight { get; set; } = 9;
    public Rect? Box { get; private set; }
    // Off the box's time range the outline is dashed: the box is placed but hides nothing on this frame.
    public bool IsActiveHere { get; private set; } = true;

    public event EventHandler<Rect>? BoxChanged;
    public event EventHandler? BoxCommitted;

    public CensorOverlay()
    {
        Cursor = new Cursor(StandardCursorType.Cross);
        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += (_, e) =>
        {
            var changed = _drawing || _dragMode != FrameOverlay.DragMode.None;
            _drawing = false;
            _dragMode = FrameOverlay.DragMode.None;
            e.Pointer.Capture(null);
            if (changed) BoxCommitted?.Invoke(this, EventArgs.Empty);
        };
        PointerCaptureLost += (_, _) => { _drawing = false; _dragMode = FrameOverlay.DragMode.None; };
    }

    public void Show(Rect? box, bool activeHere)
    {
        if (box == Box && activeHere == IsActiveHere) return;
        Box = box;
        IsActiveHere = activeHere;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Box is not { } box) return;
        var rect = ScreenRect(box, ContentRect());
        var accent = new SolidColorBrush(Color.Parse("#FF5C5C"));
        var pen = new Pen(accent, 3, IsActiveHere ? null : new DashStyle([4, 3], 0));
        context.DrawRectangle(new Pen(Brushes.Black, 5), rect);
        context.DrawRectangle(pen, rect);
        foreach (var corner in new[] { rect.TopLeft, rect.TopRight, rect.BottomLeft, rect.BottomRight })
            context.DrawRectangle(accent, new Pen(Brushes.Black, 2), new Rect(corner.X - 12, corner.Y - 12, 24, 24), 2, 2);
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (Box is not { } box || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var content = ContentRect();
        var point = e.GetPosition(this);
        _dragMode = FrameOverlay.HitTestFrame(point, ScreenRect(box, content));
        _drawing = _dragMode == FrameOverlay.DragMode.None;
        if (_drawing && !content.Contains(point)) return;
        _pointerStart = point;
        _boxStart = box;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_drawing && _dragMode == FrameOverlay.DragMode.None) return;
        var content = ContentRect();
        var point = e.GetPosition(this);
        Rect box;
        if (_drawing)
        {
            var start = ToPicture(_pointerStart, content);
            var end = ToPicture(point, content);
            box = new Rect(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y),
                Math.Max(Censors.MinimumSize, Math.Abs(end.X - start.X)), Math.Max(Censors.MinimumSize, Math.Abs(end.Y - start.Y)));
            box = new Rect(Math.Min(box.X, 1 - box.Width), Math.Min(box.Y, 1 - box.Height), box.Width, box.Height);
        }
        else
        {
            var delta = point - _pointerStart;
            box = FrameOverlay.ResizeFrame(_boxStart, _dragMode,
                delta.X / Math.Max(1, content.Width), delta.Y / Math.Max(1, content.Height));
        }
        Box = box;
        InvalidateVisual();
        BoxChanged?.Invoke(this, box);
        e.Handled = true;
    }

    private Rect ContentRect() => PreviewLayout.SourceRect(Bounds.Size, SourceWidth, SourceHeight);

    private static Point ToPicture(Point point, Rect content) => new(
        Math.Clamp((point.X - content.X) / Math.Max(1, content.Width), 0, 1),
        Math.Clamp((point.Y - content.Y) / Math.Max(1, content.Height), 0, 1));

    private static Rect ScreenRect(Rect box, Rect content) => new(
        content.X + box.X * content.Width, content.Y + box.Y * content.Height,
        box.Width * content.Width, box.Height * content.Height);
}
