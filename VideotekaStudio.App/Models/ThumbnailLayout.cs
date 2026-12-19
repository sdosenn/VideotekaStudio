using Avalonia;

namespace VideotekaStudio.App.Models;

public static class ThumbnailLayout
{
    public const double DividerSlope = -0.25;

    public static double DividerLength(double height) =>
        height * Math.Sqrt(1 + DividerSlope * DividerSlope) * 1.02;

    public static double DividerAngleRadians(bool horizontalImage) =>
        Math.Atan(-DividerSlope) + (horizontalImage ? Math.PI / 2 : 0);

    // Each image keeps at least this fraction of the width between splits.
    public const double MinimumGap = 0.1;

    // Split centres as fractions of the width; null or the wrong count means equal parts.
    public static double[] Splits(IReadOnlyList<double>? splits, int imageCount)
    {
        var count = Math.Max(0, imageCount - 1);
        if (splits is null || splits.Count != count || splits.Any(value => !double.IsFinite(value)))
            return Enumerable.Range(1, count).Select(index => index / (double)imageCount).ToArray();
        var result = splits.ToArray();
        for (var index = 0; index < count; index++)
            result[index] = Math.Clamp(result[index], MinimumGap * (index + 1), 1 - MinimumGap * (count - index));
        for (var index = 1; index < count; index++)
            result[index] = Math.Max(result[index], result[index - 1] + MinimumGap);
        return result;
    }

    // Moves one split, keeping the gaps to its neighbours and the edges.
    public static double[] MoveSplit(IReadOnlyList<double>? splits, int imageCount, int dividerIndex, double position)
    {
        var result = Splits(splits, imageCount);
        var low = dividerIndex == 0 ? MinimumGap : result[dividerIndex - 1] + MinimumGap;
        var high = dividerIndex == result.Length - 1 ? 1 - MinimumGap : result[dividerIndex + 1] - MinimumGap;
        result[dividerIndex] = Math.Clamp(position, low, Math.Max(low, high));
        return result;
    }

    public static double DividerX(int dividerIndex, int imageCount, double y, double width, double height,
        IReadOnlyList<double>? splits = null) =>
        width * Splits(splits, imageCount)[dividerIndex] + DividerSlope * (y - height / 2);

    public static double DividerCenterX(int dividerIndex, int imageCount, double width, double height,
        IReadOnlyList<double>? splits = null) =>
        DividerX(dividerIndex, imageCount, height / 2, width, height, splits);

    public static int DividerEdgeTrim(int width, int height)
    {
        var shortAxis = Math.Min(width, height);
        var longAxis = Math.Max(width, height);
        return shortAxis >= 16 && longAxis >= shortAxis * 3 ? 2 : 0;
    }

    public static Rect RegionBounds(int index, int imageCount, double width, double height, IReadOnlyList<double>? splits = null)
    {
        if (imageCount <= 1) return new Rect(0, 0, width, height);
        var leftTop = index == 0 ? 0 : DividerX(index - 1, imageCount, 0, width, height, splits);
        var leftBottom = index == 0 ? 0 : DividerX(index - 1, imageCount, height, width, height, splits);
        var rightTop = index == imageCount - 1 ? width : DividerX(index, imageCount, 0, width, height, splits);
        var rightBottom = index == imageCount - 1 ? width : DividerX(index, imageCount, height, width, height, splits);
        var left = Math.Max(0, Math.Min(leftTop, leftBottom));
        var right = Math.Min(width, Math.Max(rightTop, rightBottom));
        return new Rect(left, 0, Math.Max(1, right - left), height);
    }

    public static Point[] RegionPolygon(int index, int imageCount, double width, double height, IReadOnlyList<double>? splits = null)
    {
        if (imageCount <= 1)
            return [new Point(0, 0), new Point(width, 0), new Point(width, height), new Point(0, height)];
        var leftTop = index == 0 ? 0 : DividerX(index - 1, imageCount, 0, width, height, splits);
        var leftBottom = index == 0 ? 0 : DividerX(index - 1, imageCount, height, width, height, splits);
        var rightTop = index == imageCount - 1 ? width : DividerX(index, imageCount, 0, width, height, splits);
        var rightBottom = index == imageCount - 1 ? width : DividerX(index, imageCount, height, width, height, splits);
        return
        [
            new Point(leftTop, 0), new Point(rightTop, 0),
            new Point(rightBottom, height), new Point(leftBottom, height)
        ];
    }
}
