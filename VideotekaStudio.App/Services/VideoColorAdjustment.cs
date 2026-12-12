using System.Globalization;

namespace VideotekaStudio.App.Services;

public static class VideoColorAdjustment
{
    public static double ClampBrightness(double value) => double.IsFinite(value) ? Math.Clamp(value, -1, 1) : 0;
    public static double ClampContrast(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 2) : 1;
    public static double ClampSaturation(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 2) : 1;

    public static byte[] ApplyBgra(byte[] pixels, double brightness, double contrast, double saturation = 1)
    {
        brightness = ClampBrightness(brightness);
        contrast = ClampContrast(contrast);
        saturation = ClampSaturation(saturation);
        if (brightness == 0 && contrast == 1 && saturation == 1) return pixels;
        var result = (byte[])pixels.Clone();
        Span<double> lookup = stackalloc double[256];
        for (var i = 0; i < lookup.Length; i++)
            lookup[i] = Math.Clamp((i - 127.5) * contrast + 127.5 + brightness * 255, 0, 255);
        for (var i = 0; i + 3 < result.Length; i += 4)
        {
            var b = lookup[result[i]]; var g = lookup[result[i + 1]]; var r = lookup[result[i + 2]];
            if (saturation == 1)
            {
                result[i] = (byte)Math.Round(b); result[i + 1] = (byte)Math.Round(g); result[i + 2] = (byte)Math.Round(r);
                continue;
            }
            var luma = .2126 * r + .7152 * g + .0722 * b;
            result[i] = (byte)Math.Clamp(Math.Round(luma + (b - luma) * saturation), 0, 255);
            result[i + 1] = (byte)Math.Clamp(Math.Round(luma + (g - luma) * saturation), 0, 255);
            result[i + 2] = (byte)Math.Clamp(Math.Round(luma + (r - luma) * saturation), 0, 255);
        }
        return result;
    }

    internal static string VapourSynthFilter(double brightness, double contrast, bool bt709, double saturation = 1)
    {
        brightness = ClampBrightness(brightness);
        contrast = ClampContrast(contrast);
        saturation = ClampSaturation(saturation);
        if (brightness == 0 && contrast == 1 && saturation == 1) return string.Empty;
        var matrix = bt709 ? "709" : "470bg";
        var expression = $"x 0.5 - {contrast.ToString("0.########", CultureInfo.InvariantCulture)} * 0.5 + {brightness.ToString("0.########", CultureInfo.InvariantCulture)} + 0 max 1 min";
        var sat = saturation.ToString("0.########", CultureInfo.InvariantCulture);
        var saturationFilter = saturation == 1 ? "" : $$"""
            red = core.std.ShufflePlanes(clip, planes=0, colorfamily=vs.GRAY)
            green = core.std.ShufflePlanes(clip, planes=1, colorfamily=vs.GRAY)
            blue = core.std.ShufflePlanes(clip, planes=2, colorfamily=vs.GRAY)
            luma = core.std.Expr([red, green, blue], expr="x 0.2126 * y 0.7152 * + z 0.0722 * +")
            red = core.std.Expr([red, luma], expr="x y - {{sat}} * y + 0 max 1 min")
            green = core.std.Expr([green, luma], expr="x y - {{sat}} * y + 0 max 1 min")
            blue = core.std.Expr([blue, luma], expr="x y - {{sat}} * y + 0 max 1 min")
            clip = core.std.ShufflePlanes([red, green, blue], planes=[0, 0, 0], colorfamily=vs.RGB)
            """;
        return $$"""
            color_format = clip.format.id
            clip = core.resize.Point(clip, format=vs.RGBS, matrix_in_s="{{matrix}}")
            clip = core.std.Expr(clip, expr="{{expression}}")
            {{saturationFilter}}
            clip = core.resize.Spline36(clip, format=color_format, matrix_s="{{matrix}}")
            """;
    }
}
