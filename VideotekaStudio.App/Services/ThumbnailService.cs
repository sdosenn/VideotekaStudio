using System.Diagnostics;
using System.Globalization;
using Avalonia.Media.Imaging;

using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

public sealed class ThumbnailService
{
    public async Task<Bitmap?> CreateAsync(string path, double durationSeconds, CancellationToken cancellationToken = default)
    {
        var info = new ProcessStartInfo(ExportToolPaths.Ffmpeg)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in new[]
        {
            "-hide_banner", "-loglevel", "error", "-ss",
            (Math.Max(0, durationSeconds) / 2).ToString("0.###", CultureInfo.InvariantCulture),
            "-i", path, "-map", "0:v:0", "-an", "-frames:v", "1", "-vf",
            "scale=144:88:force_original_aspect_ratio=decrease,pad=144:88:(ow-iw)/2:(oh-ih)/2:black",
            "-f", "image2pipe", "-vcodec", "png", "pipe:1"
        }) info.ArgumentList.Add(argument);

        using var process = Process.Start(info);
        if (process is null) return null;
        await using var imageStream = new MemoryStream();
        var copyTask = process.StandardOutput.BaseStream.CopyToAsync(imageStream, cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await Task.WhenAll(copyTask, process.WaitForExitAsync(cancellationToken));
        if (process.ExitCode != 0 || imageStream.Length == 0)
        {
            _ = await errorTask;
            return null;
        }
        imageStream.Position = 0;
        return new Bitmap(imageStream);
    }
}
