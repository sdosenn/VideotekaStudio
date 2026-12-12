namespace VideotekaStudio.App.Models;

public sealed class ThumbnailWatermarkLayout
{
    public bool Enabled { get; set; } = true;
    public double CropLeft { get; set; }
    public double CropRight { get; set; }
    public double CropTop { get; set; }
    public double CropBottom { get; set; }
    public double HeightScale { get; set; } = 1;
    public double VerticalOffset { get; set; }

    public ThumbnailWatermarkLayout Clone() => new()
    {
        Enabled = Enabled,
        CropLeft = CropLeft,
        CropRight = CropRight,
        CropTop = CropTop,
        CropBottom = CropBottom,
        HeightScale = HeightScale,
        VerticalOffset = VerticalOffset
    };

    public (int Left, int Top, int Width, int Height) CropPixels(int sourceWidth, int sourceHeight)
    {
        var left = (int)Math.Round(sourceWidth * Math.Clamp(CropLeft, 0, 0.45));
        var right = (int)Math.Round(sourceWidth * Math.Clamp(CropRight, 0, 0.45));
        var top = (int)Math.Round(sourceHeight * Math.Clamp(CropTop, 0, 0.45));
        var bottom = (int)Math.Round(sourceHeight * Math.Clamp(CropBottom, 0, 0.45));
        return (left, top, Math.Max(1, sourceWidth - left - right),
            Math.Max(1, sourceHeight - top - bottom));
    }

    public double TargetHeight(double canvasWidth, double canvasHeight, double croppedWidth, double croppedHeight) =>
        Math.Min(canvasHeight / 2, canvasWidth * croppedHeight / Math.Max(1, croppedWidth) *
            Math.Clamp(HeightScale, 0.5, 1.5));

    public double TargetTop(double canvasHeight, double targetHeight) =>
        canvasHeight - targetHeight - Math.Clamp(VerticalOffset, -0.5, 0.5) * canvasHeight;
}
