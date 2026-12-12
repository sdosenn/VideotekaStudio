using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

// A conservative post-capture line alignment heuristic, not RF time-base recovery.
public sealed class SoftwareLineTbc(LineTbcSettings settings)
{
    private readonly object _gate = new();
    private double? _referenceLeft;
    private double _referenceWidth;
    private int _width;
    private int[] _left = [];
    private int[] _right = [];
    private bool[] _reliable = [];

    public void ResetReference()
    {
        lock (_gate) _referenceLeft = null;
    }

    public LineTbcReference? GetReference()
    {
        lock (_gate) return _referenceLeft is { } left ? new(_width, _left.Length, left, _referenceWidth) : null;
    }

    public void UseReference(LineTbcReference reference)
    {
        lock (_gate)
        {
            _width = reference.Width;
            _left = new int[reference.Height];
            _right = new int[reference.Height];
            _reliable = new bool[reference.Height];
            _referenceLeft = reference.Left;
            _referenceWidth = reference.ActiveWidth;
        }
    }

    public LineTbcStatistics ProcessBgra(byte[] pixels, int width, int height)
    {
        if (pixels.Length != checked(width * height * 4) || width < 16 || height < 2)
            throw new ArgumentException("A complete BGRA frame is required.");
        lock (_gate)
        {
            if (_width != width) { _width = width; _referenceLeft = null; }
            if (_left.Length != height)
            {
                _left = new int[height];
                _right = new int[height];
                _reliable = new bool[height];
                _referenceLeft = null;
            }
            Array.Clear(_reliable);
            var end = Math.Max(2, height - Math.Clamp(settings.BottomGuardLines, 0, height - 2));
            var eligible = end;
            if (!settings.Enabled) return new(false, 0, 0, 0, eligible, 0);
            var threshold = Math.Clamp(settings.BlackThreshold, 0, 96);
            var search = Math.Clamp(settings.EdgeSearchWidth, 8, Math.Max(8, width / 4));
            var widths = new List<int>();
            for (var row = 0; row < end; row++)
            {
                var line = pixels.AsSpan(row * width * 4, width * 4);
                _left[row] = FindBorder(line, width, search, threshold, fromRight: false);
                _right[row] = FindBorder(line, width, search, threshold, fromRight: true);
                if (_left[row] < 2 || _right[row] < 2) continue;
                widths.Add(width - _left[row] - _right[row]);
            }
            if (_referenceLeft is null && widths.Count >= Math.Max(8, eligible / 5))
            {
                widths.Sort();
                var activeWidth = widths[widths.Count / 2];
                var candidates = Enumerable.Range(0, eligible)
                    .Where(row => _left[row] >= 2 && _right[row] >= 2 &&
                        Math.Abs(width - _left[row] - _right[row] - activeWidth) <= 2)
                    .Select(row => _left[row]).Order().ToArray();
                if (candidates.Length >= Math.Max(8, eligible / 5))
                {
                    // Trim outlying rows before locking a stable target across frames.
                    var trim = candidates.Length / 10;
                    _referenceLeft = Math.Round(candidates.Skip(trim).Take(candidates.Length - 2 * trim).Average(),
                        MidpointRounding.AwayFromZero);
                    _referenceWidth = activeWidth;
                }
            }
            if (_referenceLeft is not { } reference)
                return new(false, 0, 0, 0, eligible, 0);

            var fieldCounts = new int[2];
            var reliableCount = 0;
            for (var row = 0; row < end; row++)
            {
                if (_left[row] < 2 || _right[row] < 2 ||
                    Math.Abs(width - _left[row] - _right[row] - _referenceWidth) > 4) continue;
                _reliable[row] = true;
                fieldCounts[row & 1]++;
                reliableCount++;
            }
            var corrected = 0;
            var maximumShift = 0;
            var maximumAllowed = Math.Clamp(settings.MaximumShift, 0, Math.Min(64, width / 4));
            // Each field is evaluated separately; no vertical resampling or field mixing.
            for (var row = 0; row < end; row++)
            {
                if (!_reliable[row] || fieldCounts[row & 1] < Math.Max(4, eligible / 10)) continue;
                var shift = (int)Math.Round(reference, MidpointRounding.AwayFromZero) - _left[row];
                if (shift == 0 || Math.Abs(shift) > maximumAllowed) continue;
                ShiftLine(pixels.AsSpan(row * width * 4, width * 4), shift);
                corrected++;
                maximumShift = Math.Max(maximumShift, Math.Abs(shift));
            }
            return new(true, reference, reliableCount, corrected, eligible, maximumShift);
        }
    }

    private static int FindBorder(ReadOnlySpan<byte> line, int width, int search, int threshold, bool fromRight)
    {
        int X(int index) => fromRight ? width - 1 - index : index;
        if (Luma(line, X(0)) > threshold || Luma(line, X(1)) > threshold) return -1;
        for (var offset = 2; offset < search; offset++)
        {
            if (Luma(line, X(offset)) <= threshold) continue;
            if (Luma(line, X(offset + 1)) <= threshold || Luma(line, X(offset + 2)) <= threshold) continue;
            var bright = 0;
            for (var sample = 0; sample < 6; sample++)
                if (Luma(line, X(offset + sample)) > threshold + 8) bright++;
            if (bright >= 4) return offset;
            // A noisy black border may contain isolated bright pixels.
        }
        return -1;
    }

    private static int Luma(ReadOnlySpan<byte> line, int x)
    {
        var offset = x * 4;
        return (line[offset + 2] * 77 + line[offset + 1] * 150 + line[offset] * 29 + 128) >> 8;
    }

    private static void ShiftLine(Span<byte> line, int pixels)
    {
        var bytes = Math.Abs(pixels) * 4;
        Span<byte> exposed;
        if (pixels > 0)
        {
            line[..^bytes].CopyTo(line[bytes..]);
            exposed = line[..bytes];
        }
        else
        {
            line[bytes..].CopyTo(line[..^bytes]);
            exposed = line[^bytes..];
        }
        exposed.Clear();
        for (var offset = 3; offset < exposed.Length; offset += 4) exposed[offset] = 255;
    }
}
