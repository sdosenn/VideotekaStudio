using System.Text.RegularExpressions;

namespace VideotekaStudio.App.Services;

internal static partial class ExportDiagnostics
{
    [GeneratedRegex(@"^Information: VideoSource track #\d+ index progress \d+%\s*$")]
    private static partial Regex IndexProgressRegex();

    internal static string Summarize(string log)
    {
        var lines = log.Replace("\r", "\n").Split('\n')
            .Where(line => !string.IsNullOrWhiteSpace(line) && !IndexProgressRegex().IsMatch(line.Trim())).ToArray();
        return string.Join(Environment.NewLine, lines.TakeLast(24));
    }

    internal static InvalidOperationException RenderFailure(string videoLog, string encoderLog, Exception? inner,
        string encoderName = "QSVEncC")
    {
        var video = Summarize(videoLog);
        var encoder = Summarize(encoderLog);
        var message = "Render failed.";
        if (video.Length > 0) message += $"\nVapourSynth: {video}";
        if (encoder.Length > 0) message += $"\n{encoderName}: {encoder}";
        if (video.Length == 0 && encoder.Length == 0 && inner is not null) message += $"\n{inner.Message}";
        var exception = new InvalidOperationException(message, inner);
        exception.Data["VapourSynth log"] = videoLog;
        exception.Data[$"{encoderName} log"] = encoderLog;
        return exception;
    }

    internal static string? SaveFailure(Exception exception, string? directory = null)
    {
        try
        {
            directory ??= Path.Combine(AppDataPaths.Config, "ExportLogs");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"export-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.log");
            var details = string.Join(Environment.NewLine, exception.Data.Keys.Cast<object>()
                .Select(key => $"\n{key}:\n{exception.Data[key]}"));
            File.WriteAllText(path, exception + Environment.NewLine + details);
            return path;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }
}
