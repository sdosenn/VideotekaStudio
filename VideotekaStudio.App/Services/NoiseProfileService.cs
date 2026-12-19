using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

// The built-in, profile-based denoise: noise_profile.py measures the tape's noise on flat areas around a frame
// and the VapourSynth pass (MotionDenoiseService) filters each frequency range by that measurement.
// Profiles are stored by content hash, so clips and projects only carry the hash.
public static class NoiseProfileService
{
    // Frames sampled around the measured position: a few seconds give more flat blocks to choose from.
    private const double Window = 3;
    private const int Frames = 8;

    // The thread-safe build (Linux) sits in .tools/vapoursynth/plugins; the DFTTest wheel autoloads from the venv.
    public static bool IsInstalled => new[] { ExportToolPaths.Plugins, ExportToolPaths.VenvPlugins }
        .Where(Directory.Exists)
        .SelectMany(directory => Directory.EnumerateFiles(directory, "*dfttest*", SearchOption.AllDirectories))
        .Any(file => Path.GetExtension(file) is ".so" or ".dll");

    public static string Store(string profile)
    {
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profile))).ToLowerInvariant();
        var path = ProfilePath(id);
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".tmp", profile);
            File.Move(path + ".tmp", path, overwrite: true);
        }
        return id;
    }

    public static string? Load(string? id) =>
        id is { Length: 64 } && File.Exists(ProfilePath(id)) ? File.ReadAllText(ProfilePath(id)) : null;

    public static bool HasProfile(string? id) => Load(id) is not null;

    private static string ProfilePath(string id) => Path.Combine(ExportToolPaths.NoiseProfileCache, id + ".json");

    // Measured noise per plane (8-bit scale) at full size, for the status line.
    public static double[] Sigma(string? id)
    {
        if (Load(id) is not { } text) return [];
        using var document = JsonDocument.Parse(text);
        return document.RootElement.GetProperty("planes").EnumerateArray()
            .Select(plane => plane[0].GetProperty("sigma").GetDouble()).ToArray();
    }

    // The Python module, written next to the caches so vspipe and python3 can import it.
    public static string ModuleDirectory()
    {
        var directory = ExportToolPaths.NoiseProfileCache;
        var path = Path.Combine(directory, "noise_profile.py");
        using var resource = typeof(NoiseProfileService).Assembly.GetManifestResourceStream("noise_profile.py")
            ?? throw new InvalidOperationException("noise_profile.py is missing from the application.");
        using var reader = new StreamReader(resource);
        var code = reader.ReadToEnd();
        if (!File.Exists(path) || File.ReadAllText(path) != code)
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(path + ".tmp", code);
            File.Move(path + ".tmp", path, overwrite: true);
        }
        return directory;
    }

    // Measures the noise on frames around position (source seconds) and returns the stored profile's hash.
    public static async Task<string> MeasureAsync(MediaInfo media, double position, CancellationToken token, ExportSettings? tools = null)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"videoteka-noise-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var start = Math.Clamp(position - Window / 2, 0, Math.Max(0, media.DurationSeconds - Window));
            var fps = Math.Max(1, media.FramesPerSecond);
            var every = Math.Max(1, (int)Math.Round(Window * fps / Frames));
            var samples = Path.Combine(directory, "samples.mkv");
            await RunAsync(Process(ExportToolPaths.Ffmpeg, "-hide_banner", "-loglevel", "error", "-y", "-ss", Hqdn3dService.Format(start),
                "-i", media.Path, "-map", "0:v:0", "-an", "-t", Hqdn3dService.Format(Window),
                "-vf", $"select='not(mod(n\\,{every}))'", "-fps_mode", "passthrough", "-c:v", "ffv1", "-level", "3", samples), token);
            var field = Hqdn3dService.IsInterlaced(media.FieldOrder) ? Hqdn3dService.BottomFirst(media.FieldOrder) ? "bff" : "tff" : "prog";
            var measure = Process(ExportToolPaths.Python, Path.Combine(ModuleDirectory(), "noise_profile.py"), "measure", samples, field);
            measure.Environment["VAPOURSYNTH_EXTRA_PLUGIN_PATH"] = tools?.ExtraPluginPath ?? ExportToolPaths.Plugins;
            measure.Environment["PYTHONPATH"] = tools?.PythonModulePath ?? ExportToolPaths.PythonModules;
            var profile = await RunAsync(measure, token);
            if (!profile.StartsWith('{')) throw new InvalidOperationException("Noise measurement returned no profile.");
            return Store(profile);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static ProcessStartInfo Process(string program, params string[] arguments)
    {
        var info = new ProcessStartInfo(program)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        return info;
    }

    private static async Task<string> RunAsync(ProcessStartInfo info, CancellationToken token)
    {
        using var process = System.Diagnostics.Process.Start(info) ?? throw new InvalidOperationException($"Could not start {info.FileName}.");
        using var registration = token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
        });
        var output = process.StandardOutput.ReadToEndAsync(token);
        var errors = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        if (process.ExitCode != 0)
        {
            var message = (await errors).Trim().Split('\n').LastOrDefault(line => line.Trim().Length > 0)?.Trim();
            throw new InvalidOperationException($"Noise measurement failed: {message}");
        }
        return await output;
    }
}
