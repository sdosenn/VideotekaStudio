using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace VideotekaStudio.App.Services;

/// <summary>Progress describes work completed; ETA always refers to the named current stage.</summary>
internal static partial class ExportProgressMonitor
{
    [GeneratedRegex(@"Frame:\s*(\d+)/(\d+)|Output\s+(\d+)\s+frames")]
    private static partial Regex FrameRegex();
    [GeneratedRegex(@"index progress\s+(\d+)%")]
    private static partial Regex IndexRegex();

    internal sealed class Forward(Action<ExportProgress> report) : IProgress<ExportProgress>
    {
        public void Report(ExportProgress value) => report(value);
    }

    internal static IProgress<ExportProgress> Range(IProgress<ExportProgress>? target, double start, double end,
        string? prefix = null)
    {
        var gate = new object();
        var last = start;
        return new Forward(value =>
        {
            lock (gate)
            {
                var percent = start + Math.Clamp(value.Percent, 0, 100) / 100 * (end - start);
                if (percent < last) return;
                last = percent;
                target?.Report(value with { Percent = percent, Status = prefix + value.Status });
            }
        });
    }

    internal sealed class Stage
    {
        private readonly double _total;
        private readonly string _status;
        private readonly string _unit;
        private readonly IProgress<ExportProgress>? _target;
        private readonly Func<double> _elapsed;
        private readonly Queue<(double Count, double Time)> _samples = new();
        private double _last;
        private double _lastReport = double.NegativeInfinity;

        internal Stage(double total, string status, IProgress<ExportProgress>? target, string unit = "frames",
            Func<double>? elapsed = null)
        {
            _total = Math.Max(1, total); _status = status; _target = target; _unit = unit;
            var timer = Stopwatch.StartNew();
            _elapsed = elapsed ?? (() => timer.Elapsed.TotalSeconds);
        }

        internal void Start(string detail = "Starting · stage ETA calculating…") =>
            _target?.Report(new ExportProgress(0, _status, detail, true));

        internal void Update(double count)
        {
            if (!double.IsFinite(count) || count < _last) return;
            count = Math.Clamp(count, 0, _total);
            var now = _elapsed();
            if (_samples.Count > 0 && count == _last) return;
            _last = count;
            if (now - _lastReport < .25 && count < _total) return;
            _lastReport = now;
            _samples.Enqueue((count, now));
            while (_samples.Count > 2 && now - _samples.Peek().Time > 15) _samples.Dequeue();
            var first = _samples.Peek();
            var span = now - first.Time;
            var rate = span >= 1 && count > first.Count ? (count - first.Count) / span : 0;
            var speed = rate > 0 ? _unit switch
            {
                "frames" => $"{rate:0.0} fps",
                "s" => $"{rate:0.00}×",
                _ => $"{rate:0.0} {_unit}/s"
            } : "speed calculating…";
            var eta = count >= _total ? "stage remaining 00:00" : rate > 0
                ? $"stage remaining ≈ {Time((_total - count) / rate)}" : "stage ETA calculating…";
            var percent = count / _total * 100;
            _target?.Report(new ExportProgress(percent, _status,
                $"{percent:0.0}% · {count:N0}/{_total:N0} {_unit} · {speed} · {eta} · stage elapsed {Time(now)}"));
        }
    }

    internal static string Time(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0) return "—";
        var span = TimeSpan.FromSeconds(Math.Min(seconds, 365 * 86400));
        return span.TotalHours >= 1 ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}" : $"{span.Minutes:00}:{span.Seconds:00}";
    }

    internal static void EnableFfmpeg(ProcessStartInfo info)
    {
        info.RedirectStandardOutput = true;
        var args = new[] { "-nostats", "-stats_period", "0.5", "-progress", "pipe:1" };
        for (var i = 0; i < args.Length; i++) info.ArgumentList.Insert(i, args[i]);
    }

    internal static async Task ReadFfmpegAsync(StreamReader reader, Stage stage, CancellationToken token, bool frames = true)
    {
        double count = 0;
        await ReadRecordsAsync(reader, line =>
        {
            var parts = line.Split('=', 2);
            if (parts.Length != 2) return;
            if (parts[0] == (frames ? "frame" : "out_time_us") &&
                double.TryParse(parts[1].Trim(), CultureInfo.InvariantCulture, out var value))
                count = frames ? value : Math.Max(0, value / 1_000_000);
            if (parts[0] == "progress") stage.Update(count);
        }, token);
    }

    internal static async Task<string> ReadVapourSynthAsync(StreamReader reader, long frames, string status,
        IProgress<ExportProgress>? target, CancellationToken token)
    {
        var log = new StringBuilder();
        var indexing = new Stage(100, status + " · Source indexing", Range(target, 0, 5), "%");
        var rendering = new Stage(frames, status, Range(target, 5, 100));
        var started = false;
        await ReadRecordsAsync(reader, line =>
        {
            log.AppendLine(line);
            var frame = FrameRegex().Match(line);
            if (frame.Success)
            {
                started = true;
                rendering.Update(long.Parse(frame.Groups[1].Success ? frame.Groups[1].Value : frame.Groups[3].Value, CultureInfo.InvariantCulture));
            }
            else if (!started && IndexRegex().Match(line) is { Success: true } index)
                indexing.Update(int.Parse(index.Groups[1].Value, CultureInfo.InvariantCulture));
        }, token);
        return log.ToString();
    }

    // Both QSVEncC and vspipe use carriage returns; ReadLineAsync alone delays updates until exit.
    internal static async Task ReadRecordsAsync(StreamReader reader, Action<string> record, CancellationToken token)
    {
        var buffer = new char[1024];
        var line = new StringBuilder();
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token)) > 0)
            foreach (var character in buffer.AsSpan(0, count))
            {
                if (character is '\r' or '\n')
                {
                    if (line.Length > 0) { record(line.ToString()); line.Clear(); }
                }
                else line.Append(character);
            }
        if (line.Length > 0) record(line.ToString());
    }
}
