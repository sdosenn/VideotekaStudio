using System.Globalization;
using System.Text;

namespace VideotekaStudio.App.Models;

public enum CensorStyle
{
    Pixelate,
    Blur,
    Black
}

// A rectangle hidden over part of a clip. Position and size are fractions of the source picture;
// Start and End are source seconds, so trimming or splitting the clip keeps the box on the same frames.
public sealed class CensorBox
{
    public double Left { get; set; } = 0.35;
    public double Top { get; set; } = 0.35;
    public double Width { get; set; } = 0.3;
    public double Height { get; set; } = 0.3;
    public double Start { get; set; }
    public double End { get; set; }
    public CensorStyle Style { get; set; }
    // "CENSORED" in big letters across the middle of the box.
    public bool ShowText { get; set; } = true;

    public CensorBox Clone() => (CensorBox)MemberwiseClone();

    public bool IsActive(double sourceTime) => sourceTime >= Start - 1e-6 && sourceTime < End - 1e-6;
}

public static class Censors
{
    public const double MinimumSize = 0.02;
    // Pixelate blocks and blur radius follow the picture height, so preview and export look alike at any size.
    private const double BlocksPerHeight = 36;
    private const double BlurRadiusPerHeight = 1 / 48d;

    public static List<CensorBox> Clone(IEnumerable<CensorBox>? boxes) => boxes?.Select(box => box.Clone()).ToList() ?? [];

    public static CensorBox Normalize(CensorBox box)
    {
        var copy = box.Clone();
        copy.Style = Enum.IsDefined(copy.Style) ? copy.Style : CensorStyle.Pixelate;
        copy.Width = Clamp(copy.Width, MinimumSize, 1, 0.3);
        copy.Height = Clamp(copy.Height, MinimumSize, 1, 0.3);
        copy.Left = Clamp(copy.Left, 0, 1 - copy.Width, 0);
        copy.Top = Clamp(copy.Top, 0, 1 - copy.Height, 0);
        copy.Start = double.IsFinite(copy.Start) ? Math.Max(0, copy.Start) : 0;
        copy.End = double.IsFinite(copy.End) ? Math.Max(copy.Start, copy.End) : copy.Start;
        return copy;
    }

    private static double Clamp(double value, double minimum, double maximum, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, minimum, Math.Max(minimum, maximum)) : fallback;

    public static string Name(CensorStyle style) => style switch
    {
        CensorStyle.Blur => "Blur",
        CensorStyle.Black => "Black box",
        _ => "Pixelate"
    };

    private static (int X, int Y, int Width, int Height) Pixels(CensorBox box, int width, int height, int alignment)
    {
        int Floor(double value) => (int)Math.Floor(value / alignment) * alignment;
        int Ceiling(double value) => (int)Math.Ceiling(value / alignment) * alignment;
        var x = Math.Clamp(Floor(box.Left * width), 0, Math.Max(0, width - alignment));
        var y = Math.Clamp(Floor(box.Top * height), 0, Math.Max(0, height - alignment));
        var right = Math.Clamp(Ceiling((box.Left + box.Width) * width), x + alignment, width);
        var bottom = Math.Clamp(Ceiling((box.Top + box.Height) * height), y + alignment, height);
        return (x, y, right - x, bottom - y);
    }

    // Preview: hides the boxes active at sourceTime in a BGRA frame. Returns the input when nothing is active.
    public static byte[] ApplyBgra(byte[] pixels, int width, int height, IReadOnlyList<CensorBox>? boxes, double sourceTime)
    {
        var active = boxes?.Where(box => box.IsActive(sourceTime)).Select(Normalize).ToList();
        if (active is not { Count: > 0 } || width <= 0 || height <= 0 || pixels.Length < width * height * 4) return pixels;
        var result = (byte[])pixels.Clone();
        foreach (var box in active)
        {
            var area = Pixels(box, width, height, 1);
            switch (box.Style)
            {
                case CensorStyle.Black: Fill(result, width, area); break;
                case CensorStyle.Blur: Blur(result, width, area, Math.Max(1, (int)Math.Round(height * BlurRadiusPerHeight))); break;
                default: Pixelate(result, width, area, Math.Max(2, (int)Math.Round(height / BlocksPerHeight))); break;
            }
            if (box.ShowText && TextLayout(area.Width, area.Height) is { } text) DrawText(result, width, area, text);
        }
        return result;
    }

    // A 5x7 pixel font for "CENSORED", one string per row; '#' is a lit cell. Preview and export draw the same cells.
    private static readonly string[] TextRows = BuildTextRows("CENSORED");

    private static string[] BuildTextRows(string text)
    {
        var glyphs = new Dictionary<char, string[]>
        {
            ['C'] = [".###.", "#...#", "#....", "#....", "#....", "#...#", ".###."],
            ['E'] = ["#####", "#....", "#....", "####.", "#....", "#....", "#####"],
            ['N'] = ["#...#", "##..#", "#.#.#", "#..##", "#...#", "#...#", "#...#"],
            ['S'] = [".####", "#....", "#....", ".###.", "....#", "....#", "####."],
            ['O'] = [".###.", "#...#", "#...#", "#...#", "#...#", "#...#", ".###."],
            ['R'] = ["####.", "#...#", "#...#", "####.", "#.#..", "#..#.", "#...#"],
            ['D'] = ["####.", "#...#", "#...#", "#...#", "#...#", "#...#", "####."]
        };
        return Enumerable.Range(0, 7).Select(row => string.Join(".", text.Select(c => glyphs[c][row]))).ToArray();
    }

    // Cell size, top-left corner and shadow offset of the text in a box of w x h pixels; null when it would not fit.
    internal static (int Scale, int X, int Y, int Shadow)? TextLayout(int width, int height)
    {
        var columns = TextRows[0].Length;
        var scale = (int)Math.Floor(Math.Min(width * 0.8 / columns, height * 0.6 / TextRows.Length));
        if (scale < 1) return null;
        var shadow = Math.Max(1, scale / 2);
        return (scale, (width - columns * scale - shadow) / 2, (height - TextRows.Length * scale - shadow) / 2, shadow);
    }

    // White letters over a black drop shadow, readable on any style.
    private static void DrawText(byte[] pixels, int stride, (int X, int Y, int Width, int Height) area, (int Scale, int X, int Y, int Shadow) text)
    {
        foreach (var (offset, value) in new[] { (text.Shadow, (byte)0), (0, (byte)255) })
            for (var row = 0; row < TextRows.Length; row++)
            for (var column = 0; column < TextRows[row].Length; column++)
            {
                if (TextRows[row][column] != '#') continue;
                var left = area.X + text.X + column * text.Scale + offset;
                var top = area.Y + text.Y + row * text.Scale + offset;
                for (var y = top; y < top + text.Scale; y++)
                for (var x = left; x < left + text.Scale; x++)
                {
                    var i = (y * stride + x) * 4;
                    pixels[i] = pixels[i + 1] = pixels[i + 2] = value;
                }
            }
    }

    private static void Fill(byte[] pixels, int stride, (int X, int Y, int Width, int Height) area)
    {
        for (var y = area.Y; y < area.Y + area.Height; y++)
        for (var x = area.X; x < area.X + area.Width; x++)
        {
            var i = (y * stride + x) * 4;
            pixels[i] = pixels[i + 1] = pixels[i + 2] = 0;
        }
    }

    private static void Pixelate(byte[] pixels, int stride, (int X, int Y, int Width, int Height) area, int block)
    {
        for (var by = area.Y; by < area.Y + area.Height; by += block)
        for (var bx = area.X; bx < area.X + area.Width; bx += block)
        {
            var right = Math.Min(bx + block, area.X + area.Width);
            var bottom = Math.Min(by + block, area.Y + area.Height);
            long b = 0, g = 0, r = 0, count = 0;
            for (var y = by; y < bottom; y++)
            for (var x = bx; x < right; x++)
            {
                var i = (y * stride + x) * 4;
                b += pixels[i]; g += pixels[i + 1]; r += pixels[i + 2]; count++;
            }
            for (var y = by; y < bottom; y++)
            for (var x = bx; x < right; x++)
            {
                var i = (y * stride + x) * 4;
                pixels[i] = (byte)(b / count); pixels[i + 1] = (byte)(g / count); pixels[i + 2] = (byte)(r / count);
            }
        }
    }

    // Three box passes per axis, edges clamped inside the box: the same blur VapourSynth's BoxBlur gives the export.
    private static void Blur(byte[] pixels, int stride, (int X, int Y, int Width, int Height) area, int radius)
    {
        var plane = new float[area.Width * area.Height];
        var line = new float[Math.Max(area.Width, area.Height)];
        for (var channel = 0; channel < 3; channel++)
        {
            for (var y = 0; y < area.Height; y++)
            for (var x = 0; x < area.Width; x++)
                plane[y * area.Width + x] = pixels[((area.Y + y) * stride + area.X + x) * 4 + channel];
            for (var pass = 0; pass < 3; pass++)
            {
                for (var y = 0; y < area.Height; y++) BoxPass(plane, y * area.Width, 1, area.Width, radius, line);
                for (var x = 0; x < area.Width; x++) BoxPass(plane, x, area.Width, area.Height, radius, line);
            }
            for (var y = 0; y < area.Height; y++)
            for (var x = 0; x < area.Width; x++)
                pixels[((area.Y + y) * stride + area.X + x) * 4 + channel] = (byte)Math.Clamp(Math.Round(plane[y * area.Width + x]), 0, 255);
        }
    }

    private static void BoxPass(float[] data, int start, int step, int count, int radius, float[] line)
    {
        for (var i = 0; i < count; i++) line[i] = data[start + i * step];
        var sum = 0f;
        for (var k = -radius; k <= radius; k++) sum += line[Math.Clamp(k, 0, count - 1)];
        for (var i = 0; i < count; i++)
        {
            data[start + i * step] = sum / (2 * radius + 1);
            sum += line[Math.Clamp(i + radius + 1, 0, count - 1)] - line[Math.Clamp(i - radius, 0, count - 1)];
        }
    }

    // Export: VapourSynth lines hiding the boxes on an integer YUV clip whose frame 0 is at sourceStart seconds.
    // Coordinates are even so every chroma subsampling lines up.
    internal static string VapourSynthFilter(IReadOnlyList<CensorBox>? boxes, double sourceStart, double fps, int width, int height)
    {
        if (boxes is not { Count: > 0 } || !(fps > 0)) return string.Empty;
        var ci = CultureInfo.InvariantCulture;
        var calls = new StringBuilder();
        foreach (var box in boxes.Select(Normalize))
        {
            var first = (long)Math.Ceiling((box.Start - sourceStart) * fps - 1e-6);
            var last = (long)Math.Ceiling((box.End - sourceStart) * fps - 1e-6) - 1;
            if (last < 0 || last < first) continue;
            var area = Pixels(box, width, height, 2);
            var block = Math.Max(2, (int)Math.Round(height / BlocksPerHeight));
            var radius = Math.Max(1, (int)Math.Round(height * BlurRadiusPerHeight));
            var text = box.ShowText && TextLayout(area.Width, area.Height) is { } layout
                ? $"({layout.Scale}, {layout.X}, {layout.Y}, {layout.Shadow})" : "None";
            calls.AppendLine(ci, $"clip = _censor(clip, {area.X}, {area.Y}, {area.Width}, {area.Height}, {first}, {last}, {(int)box.Style}, {block}, {radius}, {text})");
        }
        if (calls.Length == 0) return string.Empty;
        return $"_CENSOR_TEXT = [{string.Join(", ", TextRows.Select(row => $"'{row}'"))}]\n" + """
            def _censor_text(area, scale, tx, ty, shadow):
                # The pixel font as a one-bit mask built from runs of blank clips, scaled up with Point.
                bits = area.format.bits_per_sample
                gray = core.query_video_format(vs.GRAY, vs.INTEGER, bits, 0, 0).id
                rows = []
                for row in _CENSOR_TEXT:
                    runs, start = [], 0
                    for i in range(1, len(row) + 1):
                        if i == len(row) or row[i] != row[start]:
                            runs.append(core.std.BlankClip(area, width=i - start, height=1, format=gray, keep=True,
                                                           color=(1 << bits) - 1 if row[start] == '#' else 0))
                            start = i
                    rows.append(core.std.StackHorizontal(runs) if len(runs) > 1 else runs[0])
                mask = core.resize.Point(core.std.StackVertical(rows), len(_CENSOR_TEXT[0]) * scale, len(_CENSOR_TEXT) * scale)
                def place(left, top):
                    return core.std.AddBorders(mask, left=left, top=top, right=area.width - left - mask.width, bottom=area.height - top - mask.height)
                def solid(luma):
                    return core.std.BlankClip(area, color=([luma << (bits - 8)] + [128 << (bits - 8)] * 2)[:area.format.num_planes])
                area = core.std.MaskedMerge(area, solid(16), place(tx + shadow, ty + shadow), first_plane=True)
                return core.std.MaskedMerge(area, solid(235), place(tx, ty), first_plane=True)

            def _censor(clip, x, y, w, h, first, last, style, block, radius, text):
                first, last = max(0, first), min(clip.num_frames - 1, last)
                if last < first:
                    return clip
                bits = clip.format.bits_per_sample
                area = core.std.CropAbs(clip, w, h, x, y)
                if style == 2:
                    color = [16 << (bits - 8), 128 << (bits - 8), 128 << (bits - 8)][:clip.format.num_planes]
                    area = core.std.BlankClip(area, color=color)
                elif style == 1:
                    area = core.std.BoxBlur(area, hradius=radius, hpasses=3, vradius=radius, vpasses=3)
                else:
                    small = core.resize.Bilinear(area, max(2, w // block // 2 * 2), max(2, h // block // 2 * 2))
                    area = core.resize.Point(small, w, h)
                if text is not None:
                    area = _censor_text(area, *text)
                covered = core.std.AddBorders(area, left=x, right=clip.width - x - w, top=y, bottom=clip.height - y - h)
                # A mask per plane: a luma mask scaled to chroma would leak one chroma column past the box.
                planes = clip.format.num_planes
                mask = core.std.BlankClip(clip, width=w, height=h, color=[(1 << bits) - 1] * planes)
                mask = core.std.AddBorders(mask, left=x, right=clip.width - x - w, top=y, bottom=clip.height - y - h, color=[0] * planes)
                hidden = core.std.MaskedMerge(clip, covered, mask)
                parts = ([clip[:first]] if first > 0 else []) + [hidden[first:last + 1]] + ([clip[last + 1:]] if last + 1 < clip.num_frames else [])
                return core.std.Splice(parts) if len(parts) > 1 else parts[0]

            """ + calls;
    }
}
