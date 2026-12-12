using System.Text;
using VideotekaStudio.App.Services;

internal static class ExportProgressChecks
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

    public static async Task RunAsync()
    {
        var values = new List<ExportProgress>();
        var progress = new ExportProgressMonitor.Forward(values.Add);
        var now = 0d;
        var stage = new ExportProgressMonitor.Stage(100, "RF denoise", progress, elapsed: () => now);
        stage.Start();
        Check(values[^1].IsIndeterminate, "Startup must not invent an ETA before frames arrive.");
        now = 2; stage.Update(10);
        Check(values[^1].Detail.Contains("ETA calculating"), "The first sample must not treat filter startup as sustained throughput.");
        now = 4; stage.Update(30);
        Check(values[^1].Percent == 30 && values[^1].Detail.Contains("10.0 fps") && values[^1].Detail.Contains("00:07"),
            "ETA must use observed processing speed: 70 remaining frames at 10fps take seven seconds.");
        var previous = values.Count;
        now = 5; stage.Update(20);
        Check(values.Count == previous, "Out-of-order frame reports must not move progress backwards.");
        now = 6; stage.Update(100);
        Check(values[^1].Percent == 100 && values[^1].Detail.Contains("00:00"), "A completed stage must have zero remaining work.");
        Check(ExportProgressMonitor.Time(3661) == "1:01:01" && ExportProgressMonitor.Time(double.NaN) == "—",
            "Long ETAs and unavailable estimates must format safely.");

        values.Clear();
        var mapped = ExportProgressMonitor.Range(progress, 20, 45);
        mapped.Report(new ExportProgress(50, "Filter", "half"));
        mapped.Report(new ExportProgress(30, "Filter", "late"));
        Check(values.Count == 1 && values[0].Percent == 32.5, "Mapping a filter stage must preserve monotonic overall progress.");

        values.Clear();
        var text = "Information: VideoSource track #0 index progress 10%\r" +
            "Information: VideoSource track #0 index progress 90%\r\nFrame: 1/100\rFrame: 40/100\r" +
            "Output 100 frames in 10.0 seconds (10.0 fps)";
        using (var reader = new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(text))))
        {
            var log = await ExportProgressMonitor.ReadVapourSynthAsync(reader, 100, "QTGMC + render", progress, CancellationToken.None);
            Check(values.Any(value => value.Status.Contains("indexing")) && values[^1].Percent == 100 &&
                  log.Contains("Frame: 40/100") && log.Contains("Output 100 frames"),
                "Carriage-return progress must update live during indexing/rendering and preserve full diagnostic logs.");
        }
        values.Clear();
        using (var reader = new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(
            "frame=1\nout_time_us=40000\nprogress=continue\nframe=100\nout_time_us=4000000\nprogress=end\n"))))
            await ExportProgressMonitor.ReadFfmpegAsync(reader, new ExportProgressMonitor.Stage(100, "Decode", progress), CancellationToken.None);
        Check(values[^1].Percent == 100 && values[^1].Detail.Contains("100/100 frames"), "FFmpeg machine progress must report completed frames.");
        values.Clear();
        using (var reader = new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes("out_time_us=4000000\nprogress=end\n"))))
            await ExportProgressMonitor.ReadFfmpegAsync(reader, new ExportProgressMonitor.Stage(4, "Audio", progress, "s"), CancellationToken.None, frames: false);
        Check(values[^1].Percent == 100, "Audio/mux progress must convert FFmpeg microseconds to seconds.");
        Console.WriteLine("PASS: stage ETA from observed speed, startup uncertainty, monotonic phase mapping, CR-delimited vspipe/index logs, FFmpeg frame/audio progress and time formatting.");
    }
}
