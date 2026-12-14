using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

internal sealed class VideoSourceCache(string? directory = null)
{
    private readonly string _directory = directory ?? Path.Combine(Path.GetDirectoryName(ExportToolPaths.FrameCache)!, "video-index");
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new();

    internal string PathFor(string source, string extension)
    {
        var file = new FileInfo(source);
        var identity = $"v1|{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}";
        return Path.Combine(_directory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))) + extension);
    }

    internal async Task<double[]> TimesAsync(MediaInfo media, IProgress<ExportProgress>? progress, CancellationToken token)
    {
        var cache = PathFor(media.Path, ".json");
        var gate = Gates.GetOrAdd(cache, _ => new SemaphoreSlim(1));
        await gate.WaitAsync(token);
        try
        {
            try
            {
                if (File.Exists(cache) && JsonSerializer.Deserialize<double[]>(await File.ReadAllTextAsync(cache, token)) is { Length: > 0 } saved &&
                    saved.All(double.IsFinite))
                {
                    progress?.Report(new ExportProgress(100, "Scanning source timestamps", "Using cached source timestamps"));
                    return saved;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { Debug.WriteLine(e.Message); }

            var info = new ProcessStartInfo(ExportToolPaths.Ffprobe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var arg in new[] { "-v", "error", "-select_streams", "v:0", "-show_packets", "-show_entries", "packet=pts_time", "-of", "csv=p=0", media.Path })
                info.ArgumentList.Add(arg);
            using var process = Process.Start(info) ?? throw new InvalidOperationException("ffprobe could not be started.");
            using var cancel = token.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } });
            var errors = process.StandardError.ReadToEndAsync(token);
            var times = new List<double>();
            var stage = new ExportProgressMonitor.Stage(media.DurationSeconds, "Scanning source timestamps", progress, "s");
            while (await process.StandardOutput.ReadLineAsync(token) is { } line)
                if (double.TryParse(line.Trim(), CultureInfo.InvariantCulture, out var value) && double.IsFinite(value))
                { times.Add(value); stage.Update(Math.Max(0, value - times[0])); }
            await process.WaitForExitAsync(token);
            if (process.ExitCode != 0) throw new InvalidOperationException($"Video timestamp scan failed: {await errors}");
            if (times.Count == 0) throw new InvalidOperationException("No video frames were found in the source.");
            var sorted = times.Order().ToArray();
            var start = sorted[0];
            for (var i = 0; i < sorted.Length; i++) sorted[i] -= start;
            try
            {
                Directory.CreateDirectory(_directory);
                var temporary = cache + ".tmp";
                try
                {
                    await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(sorted), token);
                    File.Move(temporary, cache, true);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Debug.WriteLine(e.Message); }
            return sorted;
        }
        finally { gate.Release(); }
    }

    // Each renderer writes its own working copy. A completed index is published
    // atomically, so concurrent exports/stills never write into the same BS index.
    internal void RestoreBestSource(string source, string working) => Copy(source, working, publish: false);
    internal void StoreBestSource(string source, string working) => Copy(source, working, publish: true);
    private void Copy(string source, string working, bool publish)
    {
        try
        {
            var cache = PathFor(source, ".bsindex");
            var from = publish ? working : cache;
            var to = publish ? cache : working;
            // BestSource cachemode 2 stores a source-path subtree, not a single file.
            if (Directory.Exists(from))
            {
                foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
                    CopyFile(file, Path.Combine(to, Path.GetRelativePath(from, file)), publish);
            }
            else if (File.Exists(from)) CopyFile(from, to, publish);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Debug.WriteLine(e.Message); }
    }

    private static void CopyFile(string from, string to, bool atomic)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        if (!atomic) { File.Copy(from, to, true); return; }
        var temporary = to + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.Copy(from, temporary); File.Move(temporary, to, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
