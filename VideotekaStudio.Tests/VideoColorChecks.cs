using System.Text.Json;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

internal static class VideoColorChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static void Run()
    {
        byte[] original = [0, 128, 255, 127, 80, 100, 120, 255];
        var saved = (byte[])original.Clone();
        Check(VideoColorAdjustment.ApplyBgra(original, 0, 1).SequenceEqual(original),
            "Neutral clip brightness and contrast must preserve every pixel.");
        var adjusted = VideoColorAdjustment.ApplyBgra(original, .1, .5);
        Check(adjusted[0] == 89 && adjusted[1] == 153 && adjusted[2] == 217 &&
              adjusted[3] == 127 && adjusted[7] == 255, "RGB adjustment must preserve alpha and use the same normalized contrast/brightness formula as export.");
        Check(original.SequenceEqual(saved) && VideoColorAdjustment.ApplyBgra(original, .1, .5).SequenceEqual(adjusted),
            "Dragging sliders must always repaint the original cached frame without accumulating the previous adjustment.");
        Check(VideoColorAdjustment.ApplyBgra(original, 1, 0).Where((_, index) => index % 4 != 3).All(value => value == 255) &&
              VideoColorAdjustment.ApplyBgra(original, -1, 0).Where((_, index) => index % 4 != 3).All(value => value == 0),
            "Brightness extremes must clamp RGB channels safely.");
        Check(VideoColorAdjustment.ClampBrightness(double.NaN) == 0 && VideoColorAdjustment.ClampContrast(double.PositiveInfinity) == 1,
            "Invalid saved color values must restore to neutral defaults.");
        byte[] color = [50, 100, 200, 123];
        var gray = VideoColorAdjustment.ApplyBgra(color, 0, 1, 0);
        Check(gray[0] == 118 && gray[1] == 118 && gray[2] == 118 && gray[3] == 123 && color[2] == 200,
            "Zero saturation must produce luminance-preserving gray without changing alpha or the source frame.");
        Check(VideoColorAdjustment.ClampSaturation(double.NaN) == 1 && VideoColorAdjustment.ClampSaturation(99) == 2,
            "Invalid saturation must restore neutral, and excess saturation must clamp safely.");
        var oldClip = JsonSerializer.Deserialize<ProjectClipState>("{}")!;
        Check(oldClip.Brightness == 0 && oldClip.Contrast == 1 && oldClip.Saturation == 1, "Existing projects must retain their original appearance.");
        var project = new ProjectDocument { TimelineClips = [new() { Brightness = .2, Contrast = 1.3, Saturation = .4 }] };
        var restored = JsonSerializer.Deserialize<ProjectDocument>(JsonSerializer.Serialize(project))!;
        Check(restored.TimelineClips[0] is { Brightness: .2, Contrast: 1.3, Saturation: .4 },
            "Project files and undo snapshots must preserve per-clip color adjustments.");
        Check(VideoColorAdjustment.VapourSynthFilter(0, 1, true) == "" &&
              VideoColorAdjustment.VapourSynthFilter(.1, .5, true).Contains("matrix_in_s=\"709\"") &&
              VideoColorAdjustment.VapourSynthFilter(.1, .5, false).Contains("matrix_in_s=\"470bg\""),
            "Export must skip neutral color changes and use the correct output color matrix.");
        Console.WriteLine("PASS: instant cached-frame brightness/contrast, neutral defaults, clipping, alpha preservation, project/history persistence, and export color matrices.");
    }
}
