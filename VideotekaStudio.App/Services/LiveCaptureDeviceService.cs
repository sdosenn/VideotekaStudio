using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace VideotekaStudio.App.Services;

public sealed record CaptureVideoMode(string PixelFormat, string FfmpegFormat, int Width, int Height, double Fps)
{
    public bool Interlaced { get; init; }
    public bool CopyVideo => FfmpegFormat is "mjpeg" or "h264" or "hevc";
    public override string ToString() => $"{Width}×{Height} · {Fps:0.###} fps · {PixelFormat}";
    public string FfmpegFps => Fps.ToString("0.###", CultureInfo.InvariantCulture);
}

public sealed record CaptureVideoInput(string Path, string Name, IReadOnlyList<CaptureVideoMode> Modes)
{
    public override string ToString() => $"{Name} · {Path}";
}

public sealed record CaptureAudioInput(string Name, bool IsNone = false)
{
    public override string ToString() => IsNone ? "No audio" : Name;
}

public sealed class LiveCaptureDeviceService
{
    public async Task<IReadOnlyList<CaptureVideoInput>> ListVideoInputsAsync()
    {
        var devices = new List<CaptureVideoInput>();
        foreach (var path in Directory.GetFiles("/dev", "video*").OrderBy(path => path, StringComparer.Ordinal))
        {
            var info = await RunAsync("v4l2-ctl", "-d", path, "--all");
            if (info.ExitCode != 0) continue;
            var capsStart = info.Output.IndexOf("Device Caps", StringComparison.OrdinalIgnoreCase);
            var capsEnd = capsStart < 0 ? -1 : info.Output.IndexOf("Media Driver Info", capsStart, StringComparison.OrdinalIgnoreCase);
            var deviceCaps = capsStart < 0 ? info.Output :
                info.Output[capsStart..(capsEnd < 0 ? info.Output.Length : capsEnd)];
            if (!deviceCaps.Contains("Video Capture", StringComparison.OrdinalIgnoreCase)) continue;

            var name = info.Output.Split('\n')
                .FirstOrDefault(line => line.TrimStart().StartsWith("Card type", StringComparison.OrdinalIgnoreCase))?
                .Split(':', 2).LastOrDefault()?.Trim();
            var formats = await RunAsync("v4l2-ctl", "-d", path, "--list-formats-ext");
            var modes = ParseModes(formats.Output);
            // Analog capture drivers may enumerate only the pixel format. Their
            // active TV standard determines the size and frame rate instead.
            if (modes.Count == 0 && ParseCurrentMode(info.Output) is { } currentMode)
                modes = new[] { currentMode };
            if (Regex.IsMatch(info.Output, @"Field\s*:\s*Interlaced", RegexOptions.IgnoreCase))
                modes = modes.Select(mode => mode with { Interlaced = true }).ToArray();
            if (modes.Count == 0) continue;
            devices.Add(new CaptureVideoInput(path, string.IsNullOrWhiteSpace(name) ? Path.GetFileName(path) : name,
                modes));
        }
        return devices;
    }

    internal static IReadOnlyList<CaptureVideoMode> ParseModes(string output)
    {
        var modes = new List<CaptureVideoMode>();
        string? pixelFormat = null;
        string? ffmpegFormat = null;
        var width = 0;
        var height = 0;
        foreach (var line in output.Split('\n'))
        {
            var format = Regex.Match(line, @"\[\d+\]:\s*'([^']+)'", RegexOptions.IgnoreCase);
            if (format.Success)
            {
                pixelFormat = format.Groups[1].Value.ToUpperInvariant();
                ffmpegFormat = FfmpegFormat(pixelFormat);
                width = height = 0;
                continue;
            }
            var size = Regex.Match(line, @"Size:\s*Discrete\s+(\d+)x(\d+)", RegexOptions.IgnoreCase);
            if (size.Success)
            {
                width = int.Parse(size.Groups[1].Value, CultureInfo.InvariantCulture);
                height = int.Parse(size.Groups[2].Value, CultureInfo.InvariantCulture);
                continue;
            }
            var interval = Regex.Match(line, @"Interval:\s*Discrete.*?\(([\d.]+)\s+fps\)",
                RegexOptions.IgnoreCase);
            if (interval.Success && ffmpegFormat is not null && pixelFormat is not null && width > 0 && height > 0 &&
                double.TryParse(interval.Groups[1].Value, CultureInfo.InvariantCulture, out var fps) && fps > 0)
                modes.Add(new CaptureVideoMode(pixelFormat, ffmpegFormat, width, height, fps));
        }
        return modes;
    }

    internal static CaptureVideoMode? ParseCurrentMode(string output)
    {
        var size = Regex.Match(output, @"Width/Height\s*:\s*(\d+)\s*/\s*(\d+)", RegexOptions.IgnoreCase);
        var format = Regex.Match(output, @"Pixel Format\s*:\s*'([^']+)'", RegexOptions.IgnoreCase);
        if (!size.Success || !format.Success) return null;
        var pixelFormat = format.Groups[1].Value.ToUpperInvariant();
        var ffmpegFormat = FfmpegFormat(pixelFormat);
        if (ffmpegFormat is null) return null;
        var width = int.Parse(size.Groups[1].Value, CultureInfo.InvariantCulture);
        var height = int.Parse(size.Groups[2].Value, CultureInfo.InvariantCulture);
        var interval = Regex.Match(output, @"Frames per second\s*:\s*([\d.]+)", RegexOptions.IgnoreCase);
        var fps = interval.Success && double.TryParse(interval.Groups[1].Value, CultureInfo.InvariantCulture, out var reportedFps)
            ? reportedFps : 0;
        if (fps <= 0)
        {
            var standard = Regex.Match(output, @"Video Standard\s*=\s*[^\r\n]+\r?\n\s*([^\r\n]+)", RegexOptions.IgnoreCase);
            if (standard.Success)
            {
                var name = standard.Groups[1].Value;
                if (name.Contains("PAL", StringComparison.OrdinalIgnoreCase) || name.Contains("SECAM", StringComparison.OrdinalIgnoreCase))
                    fps = name.Contains("PAL-M", StringComparison.OrdinalIgnoreCase) || name.Contains("PAL-60", StringComparison.OrdinalIgnoreCase)
                        ? 30000d / 1001 : 25;
                else if (name.Contains("NTSC", StringComparison.OrdinalIgnoreCase)) fps = 30000d / 1001;
            }
        }
        return width > 0 && height > 0 && fps > 0
            ? new CaptureVideoMode(pixelFormat, ffmpegFormat, width, height, fps) : null;
    }

    private static string? FfmpegFormat(string pixelFormat) => pixelFormat switch
    {
        "MJPG" or "JPEG" => "mjpeg",
        "H264" => "h264",
        "HEVC" => "hevc",
        "YUYV" => "yuyv422",
        "UYVY" => "uyvy422",
        "YU12" => "yuv420p",
        "NV12" => "nv12",
        "RGB3" => "rgb24",
        "BGR3" => "bgr24",
        _ => null
    };

    public async Task<IReadOnlyList<CaptureAudioInput>> ListAudioInputsAsync()
    {
        var result = new List<CaptureAudioInput> { new("No audio", true) };
        var sources = await RunAsync("pactl", "list", "short", "sources");
        if (sources.ExitCode != 0)
            throw new InvalidOperationException($"Could not list PipeWire/PulseAudio sources: {sources.Output.Trim()}");
        foreach (var line in sources.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var columns = line.Split('\t');
            if (columns.Length < 2 || string.IsNullOrWhiteSpace(columns[1])) continue;
            result.Add(new CaptureAudioInput(columns[1]));
        }
        return result;
    }

    private static async Task<(int ExitCode, string Output)> RunAsync(string command, params string[] arguments)
    {
        var info = new ProcessStartInfo(command)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new InvalidOperationException($"{command} could not be started.");
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await outputTask + await errorTask);
    }
}
