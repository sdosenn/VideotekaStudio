using System.Globalization;
using System.Text;

namespace VideotekaStudio.App.Models;

public enum IntroEffect
{
    None,
    FadeIn,
    CrtTurnOn
}

// Visible picture at one moment of an intro: overall level and the centered window that is shown.
public readonly record struct IntroFrame(double Level, double Width, double Height)
{
    public static readonly IntroFrame Full = new(1, 1, 1);
    public bool IsFull => Level >= 1 && Width >= 1 && Height >= 1;
}

public static class IntroEffects
{
    public const double MinimumDuration = 0.2;
    public const double MaximumDuration = 5;
    // CRT: the tube stays dark briefly, then the picture snaps open vertically and only then widens slowly.
    private const double CrtDarkFraction = 0.15;
    private const double CrtHeightFraction = 0.3;

    public static IntroEffect Normalize(IntroEffect effect) => Enum.IsDefined(effect) ? effect : IntroEffect.None;

    public static double DefaultDuration(IntroEffect effect) => effect == IntroEffect.CrtTurnOn ? 0.8 : 1;

    public static double ClampDuration(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, MinimumDuration, MaximumDuration) : 1;

    public static string Name(IntroEffect effect) => Normalize(effect) switch
    {
        IntroEffect.FadeIn => "Fade in from black",
        IntroEffect.CrtTurnOn => "CRT TV turn-on",
        _ => "Off"
    };

    public static IntroFrame At(IntroEffect effect, double duration, double time)
    {
        effect = Normalize(effect);
        duration = ClampDuration(duration);
        if (effect == IntroEffect.None || !double.IsFinite(time) || time >= duration) return IntroFrame.Full;
        var progress = Math.Max(0, time) / duration;
        if (effect == IntroEffect.FadeIn) return new IntroFrame(progress, 1, 1);
        var opening = (progress - CrtDarkFraction) / (1 - CrtDarkFraction);
        if (opening <= 0) return new IntroFrame(1, 0, 0);
        var heightSpan = (CrtHeightFraction - CrtDarkFraction) / (1 - CrtDarkFraction);
        return new IntroFrame(1, EaseOut(opening), EaseOut(opening / heightSpan));
    }

    private static double EaseOut(double value)
    {
        value = Math.Clamp(value, 0, 1);
        return 1 - Math.Pow(1 - value, 3);
    }

    // Expects even-sized integer YUV after the final format conversion; frame 0 is `offset` seconds into the clip.
    internal static string VapourSynthFilter(IntroEffect effect, double duration, double offset, double fps)
    {
        effect = Normalize(effect);
        duration = ClampDuration(duration);
        offset = Math.Max(0, offset);
        if (effect == IntroEffect.None || offset >= duration || !(fps > 0)) return string.Empty;
        var count = Math.Max(1, (int)Math.Ceiling((duration - offset) * fps - 1e-6));
        var ci = CultureInfo.InvariantCulture;
        var values = new StringBuilder();
        for (var n = 0; n < count; n++)
        {
            var frame = At(effect, duration, offset + n / fps);
            values.Append(ci, $"({frame.Level:0.######}, {frame.Width:0.######}, {frame.Height:0.######}),");
        }
        return $$"""
            _intro_shift = clip.format.bits_per_sample - 8
            _intro_color = [16 << _intro_shift, 128 << _intro_shift, 128 << _intro_shift]
            _intro_black = core.std.BlankClip(clip, color=_intro_color)
            _intro_source = clip
            _intro_values = [{{values}}]
            def _intro_frame(n):
                level, width, height = _intro_values[n]
                if level < 1:
                    return core.std.Merge(_intro_black, _intro_source, weight=level)
                w = int(_intro_source.width * width) // 2 * 2
                h = int(_intro_source.height * height) // 2 * 2
                if w < 2 or h < 2:
                    return _intro_black
                left = (_intro_source.width - w) // 4 * 2
                top = (_intro_source.height - h) // 4 * 2
                right = _intro_source.width - w - left
                bottom = _intro_source.height - h - top
                window = core.std.Crop(_intro_source, left=left, right=right, top=top, bottom=bottom)
                return core.std.AddBorders(window, left=left, right=right, top=top, bottom=bottom, color=_intro_color)
            _intro_count = min(len(_intro_values), clip.num_frames)
            _intro_head = core.std.FrameEval(clip[:_intro_count], _intro_frame)
            clip = _intro_head + clip[_intro_count:] if _intro_count < clip.num_frames else _intro_head
            """;
    }
}
