using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

// A timeline export keeps its finished video pieces next to the output until it completes.
// Exporting the same timeline to the same file again reuses every piece whose source and settings are unchanged.
public sealed partial class ExportService
{
    private static readonly TimeSpan ResumeLifetime = TimeSpan.FromDays(14);

    public static string ResumeDirectory(string outputPath)
    {
        var fullPath = Path.GetFullPath(outputPath);
        return Path.Combine(Path.GetDirectoryName(fullPath)!, $".videoteka-resume-{Hash(fullPath)[..16]}");
    }

    public static bool HasResumableParts(string outputPath) =>
        Directory.Exists(ResumeDirectory(outputPath)) &&
        Directory.EnumerateFiles(ResumeDirectory(outputPath), "segment-*.mkv").Any(path => !path.EndsWith(".partial.mkv"));

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    // Everything that shapes a piece's pixels: the source file, the range and the export settings (tool paths excluded).
    private static string SegmentKey(MediaInfo media, double start, double end, ExportSettings settings, WatermarkSettings? watermark, bool includeVideo)
    {
        var source = new FileInfo(media.Path);
        var settingsJson = JsonSerializer.SerializeToNode(settings)!.AsObject();
        foreach (var tool in new[] { nameof(ExportSettings.VspipePath), nameof(ExportSettings.QsvEncPath),
                     nameof(ExportSettings.ExtraPluginPath), nameof(ExportSettings.PythonModulePath) })
            settingsJson.Remove(tool);
        var key = new JsonObject
        {
            ["source"] = Path.GetFullPath(media.Path),
            ["size"] = source.Exists ? source.Length : -1,
            ["modified"] = source.Exists ? source.LastWriteTimeUtc.Ticks : 0,
            ["start"] = Math.Round(start, 6),
            ["end"] = Math.Round(end, 6),
            ["video"] = includeVideo,
            ["settings"] = settingsJson,
            ["watermark"] = watermark is null ? null : JsonSerializer.SerializeToNode(watermark),
            ["watermarkImage"] = watermark?.ImagePath is { } image && File.Exists(image) ? File.GetLastWriteTimeUtc(image).Ticks : 0
        };
        return Hash(key.ToJsonString())[..20];
    }

    // Removes pieces this export no longer needs, leftovers of interrupted pieces, and resume folders nobody came back to.
    private static void PrepareResumeDirectory(string directory, IReadOnlySet<string> keep)
    {
        foreach (var old in Directory.EnumerateDirectories(Path.GetDirectoryName(directory)!, ".videoteka-resume-*"))
            if (old != directory && Directory.GetLastWriteTimeUtc(old) < DateTime.UtcNow - ResumeLifetime)
                try { Directory.Delete(old, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        Directory.CreateDirectory(directory);
        foreach (var file in Directory.EnumerateFiles(directory))
            if (!keep.Contains(file)) File.Delete(file);
        foreach (var folder in Directory.EnumerateDirectories(directory))
            Directory.Delete(folder, recursive: true);
    }

    // Rough upper estimates, so a long export stops before it starts instead of hours later on a full drive.
    private static void CheckFreeSpace(string directory, IReadOnlyList<(double Seconds, bool Done, MediaInfo? Denoised, double Fps)> pieces,
        ExportSettings settings)
    {
        long free;
        try { free = new DriveInfo(directory).AvailableFreeSpace; }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException) { return; }
        var bitsPerPixel = settings.VideoCodec.Equals("h264", StringComparison.OrdinalIgnoreCase) ? .2 : .12;
        double OutputBytes(double seconds, double fps) =>
            seconds * settings.OutputWidth * settings.OutputHeight * fps * (settings.EnableDeinterlace ? 2 : 1) * bitsPerPixel / 8;
        double LosslessBytes(MediaInfo media, double seconds)
        {
            var file = new FileInfo(media.Path);
            if (media.VideoCodec.Equals("ffv1", StringComparison.OrdinalIgnoreCase) && file.Exists && media.DurationSeconds > 0)
                return file.Length / media.DurationSeconds * seconds;
            return seconds * media.FramesPerSecond * media.Width * media.Height * 2 * 1.25 * .7;
        }
        var remaining = pieces.Where(piece => !piece.Done).Sum(piece => OutputBytes(piece.Seconds, piece.Fps));
        var whole = pieces.Sum(piece => OutputBytes(piece.Seconds, piece.Fps));
        var lossless = pieces.Where(piece => !piece.Done && piece.Denoised is not null)
            .Select(piece => LosslessBytes(piece.Denoised!, piece.Seconds)).DefaultIfEmpty(0).Max();
        var needed = (long)(remaining + whole + lossless) + (2L << 30);
        if (free < needed)
            throw new InvalidOperationException(
                $"Not enough free space next to the output file: about {needed / 1e9:0} GB needed, {free / 1e9:0} GB free. " +
                "Free some space or export to another drive.");
    }
}
