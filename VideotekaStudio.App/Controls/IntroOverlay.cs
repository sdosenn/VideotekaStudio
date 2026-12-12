using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Controls;

// Darkens the output frame the way the exported intro does, so preview needs no extra pixel pass.
public sealed class IntroOverlay : Control
{
    private IntroFrame _frame = IntroFrame.Full;
    private Rect _output = new(0, 0, 1, 1);

    public void Show(IntroFrame frame, double left, double top, double width, double height)
    {
        var output = new Rect(left, top, width, height);
        if (frame == _frame && output == _output) return;
        _frame = frame;
        _output = output;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_frame.IsFull) return;
        var frame = new Rect(Bounds.Width * _output.X, Bounds.Height * _output.Y,
            Bounds.Width * _output.Width, Bounds.Height * _output.Height);
        if (_frame.Level < 1)
        {
            context.FillRectangle(new SolidColorBrush(Colors.Black, 1 - _frame.Level), frame);
            return;
        }
        var width = frame.Width * _frame.Width;
        var height = frame.Height * _frame.Height;
        var window = new Rect(frame.Center.X - width / 2, frame.Center.Y - height / 2, width, height);
        context.FillRectangle(Brushes.Black, new Rect(frame.Left, frame.Top, frame.Width, window.Top - frame.Top));
        context.FillRectangle(Brushes.Black, new Rect(frame.Left, window.Bottom, frame.Width, frame.Bottom - window.Bottom));
        context.FillRectangle(Brushes.Black, new Rect(frame.Left, window.Top, window.Left - frame.Left, window.Height));
        context.FillRectangle(Brushes.Black, new Rect(window.Right, window.Top, frame.Right - window.Right, window.Height));
    }
}
