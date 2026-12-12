using Avalonia;

namespace VideotekaStudio.App.Models;

public static class ThumbnailLayout
{
    public const double DividerSlope = -0.25;

    public static double DividerLength(double height) =>
        height * Math.Sqrt(1 + DividerSlope * DividerSlope) * 1.02;

    public static double DividerAngleRadians(bool horizontalImage) =>
        Math.Atan(-DividerSlope) + (horizontalImage ? Math.PI / 2 : 0);

    public static double DividerX(int dividerIndex, int imageCount, double y, double width, double height) =>
        width * (dividerIndex + 1d) / imageCount + DividerSlope * (y - height / 2);

    public static double DividerCenterX(int dividerIndex, int imageCount, double width, double height) =>
        DividerX(dividerIndex, imageCount, height / 2, width, height);

    public static int DividerEdgeTrim(int width, int height)
    {
        var shortAxis = Math.Min(width, height);
        var longAxis = Math.Max(width, height);
        return shortAxis >= 16 && longAxis >= shortAxis * 3 ? 2 : 0;
    }

    public static Rect RegionBounds(int index, int imageCount, double width, double height)
    {
        if (imageCount <= 1) return new Rect(0, 0, width, height);
        var leftTop = index == 0 ? 0 : DividerX(index - 1, imageCount, 0, width, height);
        var leftBottom = index == 0 ? 0 : DividerX(index - 1, imageCount, height, width, height);
        var rightTop = index == imageCount - 1 ? width : DividerX(index, imageCount, 0, width, height);
        var rightBottom = index == imageCount - 1 ? width : DividerX(index, imageCount, height, width, height);
        var left = Math.Max(0, Math.Min(leftTop, leftBottom));
        var right = Math.Min(width, Math.Max(rightTop, rightBottom));
        return new Rect(left, 0, Math.Max(1, right - left), height);
    }

    public static Point[] RegionPolygon(int index, int imageCount, double width, double height)
    {
        if (imageCount <= 1)
            return [new Point(0, 0), new Point(width, 0), new Point(width, height), new Point(0, height)];
        var leftTop = index == 0 ? 0 : DividerX(index - 1, imageCount, 0, width, height);
        var leftBottom = index == 0 ? 0 : DividerX(index - 1, imageCount, height, width, height);
        var rightTop = index == imageCount - 1 ? width : DividerX(index, imageCount, 0, width, height);
        var rightBottom = index == imageCount - 1 ? width : DividerX(index, imageCount, height, width, height);
        return
        [
            new Point(leftTop, 0), new Point(rightTop, 0),
            new Point(rightBottom, height), new Point(leftBottom, height)
        ];
    }
}
