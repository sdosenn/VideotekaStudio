using Avalonia;

namespace VideotekaStudio.App.Controls;

internal static class PreviewLayout
{
    public static Rect SourceRect(Size bounds, int sourceWidth, int sourceHeight)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return new Rect();
        var width = Math.Max(1, sourceWidth);
        var height = Math.Max(1, sourceHeight);
        var scale = Math.Min(bounds.Width / width, bounds.Height / height);
        var scaledWidth = width * scale;
        var scaledHeight = height * scale;
        return new Rect((bounds.Width - scaledWidth) / 2, (bounds.Height - scaledHeight) / 2,
            scaledWidth, scaledHeight);
    }
}
