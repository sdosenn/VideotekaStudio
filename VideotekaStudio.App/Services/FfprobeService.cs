using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

public sealed class FfprobeService
{
    public async Task<MediaInfo> ProbeAsync(string path, CancellationToken cancellationToken = default)
    {
        var startInfo = new ProcessStartInfo(ExportToolPaths.Ffprobe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var argument in new[] { "-v", "error", "-show_streams", "-show_format", "-of", "json", path })
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("ffprobe could not be started.");
        var jsonTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        var json = await jsonTask;
        var error = await errorTask;
        if (process.ExitCode != 0) throw new InvalidOperationException($"ffprobe error: {error}");

        using var document = JsonDocument.Parse(json);
        var streams = document.RootElement.GetProperty("streams");
        // Cover art in MP3/M4A files is reported as a one-frame video stream; it is not a picture track.
        var video = streams.EnumerateArray().FirstOrDefault(x => x.GetProperty("codec_type").GetString() == "video" &&
            !(x.TryGetProperty("disposition", out var disposition) && disposition.TryGetProperty("attached_pic", out var pic) && pic.GetInt32() == 1));
        var audio = streams.EnumerateArray().FirstOrDefault(x => x.GetProperty("codec_type").GetString() == "audio");
        var hasVideo = video.ValueKind != JsonValueKind.Undefined;
        if (!hasVideo && audio.ValueKind == JsonValueKind.Undefined)
            throw new InvalidOperationException($"{Path.GetFileName(path)} has no video or audio stream.");
        var format = document.RootElement.GetProperty("format");
        var fps = hasVideo ? ParseFraction(video.TryGetProperty("avg_frame_rate", out var fpsElement) ? fpsElement.GetString() ?? "25/1" : "25/1") : 25;
        var duration = format.TryGetProperty("duration", out var durationElement)
            ? double.Parse(durationElement.GetString() ?? "0", CultureInfo.InvariantCulture)
            : audio.ValueKind != JsonValueKind.Undefined && audio.TryGetProperty("duration", out var audioDuration)
                ? double.Parse(audioDuration.GetString() ?? "0", CultureInfo.InvariantCulture) : 0;
        // FLAC written through a pipe has no total sample count, so ffprobe reports no duration at all.
        if (!(duration > 0)) duration = await MeasureDurationAsync(path, hasVideo ? "0:v:0" : "0:a:0", cancellationToken);
        var audioDescription = audio.ValueKind == JsonValueKind.Undefined
            ? "No audio"
            : $"{audio.GetProperty("codec_name").GetString()?.ToUpperInvariant()} · {ReadInt(audio, "sample_rate") / 1000.0:0.#} kHz · {ReadInt(audio, "channels")} ch";

        if (!hasVideo)
            return new MediaInfo(path, Path.GetFileName(path), 0, 0, fps, duration, "None", "progressive",
                audioDescription, HasVideoStream: false);
        return new MediaInfo(
            path,
            Path.GetFileName(path),
            video.GetProperty("width").GetInt32(),
            video.GetProperty("height").GetInt32(),
            fps,
            duration,
            video.GetProperty("codec_name").GetString()?.ToUpperInvariant() ?? "Unknown",
            video.TryGetProperty("field_order", out var order) ? order.GetString() ?? "unknown" : "unknown",
            audioDescription);
    }

    // Reads every packet without decoding (well under a second for an hour of FLAC) and takes the end time.
    private static async Task<double> MeasureDurationAsync(string path, string stream, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo(ExportToolPaths.Ffmpeg) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in new[] { "-v", "error", "-nostdin", "-nostats", "-i", path, "-map", stream, "-c", "copy",
                     "-f", "null", "-progress", "pipe:1", "-" })
            info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("ffmpeg could not be started.");
        var errors = process.StandardError.ReadToEndAsync(cancellationToken);
        var duration = 0d;
        while (await process.StandardOutput.ReadLineAsync(cancellationToken) is { } line)
            if (line.StartsWith("out_time_us=") && long.TryParse(line[12..], out var microseconds))
                duration = Math.Max(duration, microseconds / 1_000_000d);
        await process.WaitForExitAsync(cancellationToken);
        await errors;
        return duration;
    }

    private static int ReadInt(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)) return 0;
        return value.ValueKind == JsonValueKind.String
            ? int.TryParse(value.GetString(), out var number) ? number : 0
            : value.GetInt32();
    }

    private static double ParseFraction(string value)
    {
        var parts = value.Split('/');
        if (parts.Length != 2 || !double.TryParse(parts[0], CultureInfo.InvariantCulture, out var numerator) ||
            !double.TryParse(parts[1], CultureInfo.InvariantCulture, out var denominator) || denominator == 0) return 25;
        return numerator / denominator;
    }
}
