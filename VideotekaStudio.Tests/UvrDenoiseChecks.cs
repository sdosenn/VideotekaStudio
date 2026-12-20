using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

internal static class UvrDenoiseChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static async Task<string> RunAsync(string program, params string[] arguments)
    {
        var info = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new Exception($"{program}: {await errors}");
        return await output + await errors;
    }

    public static async Task RunAsync(bool integration)
    {
        var uvr = new AudioDenoiseSettings { Enabled = true, Method = AudioDenoiseMethod.UvrDenoiseDebleed };
        Check(AudioDenoiseService.IsEnabled(uvr) == UvrDenoiseService.IsInstalled,
            "UVR denoise must be on exactly when it is enabled and installed, without a noise profile.");
        Check(!AudioDenoiseService.StreamsInPreview(uvr), "UVR denoise must not stream through the spectral preview filter.");
        Check(!AudioDenoiseService.IsEnabled(uvr with { Enabled = false }), "Disabled UVR denoise must stay off.");
        var saved = JsonSerializer.Deserialize<ProjectDocument>(JsonSerializer.Serialize(new ProjectDocument
            { TimelineClips = [new() { SourcePath = "a.mkv", AudioDenoise = uvr }] }))!;
        Check(saved is { Version: 25 } && saved.TimelineClips[0].AudioDenoise.Method == AudioDenoiseMethod.UvrDenoiseDebleed,
            "The denoise method must be saved with the project.");
        var legacy = JsonSerializer.Deserialize<AudioDenoiseSettings>("""{"Enabled":true,"ReductionDb":12}""")!;
        Check(legacy.Method == AudioDenoiseMethod.Spectral, "Older projects must keep the spectral method.");
        if (integration) await CleanAsync();
        Console.WriteLine("PASS: UVR Denoise-Debleed: method selection, preview routing, project save" +
            (integration ? ", and actual GPU/CPU cleaning that keeps the tone and timing and removes hiss." : "."));
    }

    private static async Task CleanAsync()
    {
        Check(UvrDenoiseService.IsInstalled, "UVR integration needs: tools/setup.py");
        var directory = Path.Combine(Path.GetTempPath(), $"videoteka-uvr-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string? cleaned = null;
        try
        {
            // A 330 Hz tone under hiss, 14 s: longer than one 11 s model chunk, so the overlap is exercised.
            var source = Path.Combine(directory, "tape.wav");
            await RunAsync(VideotekaStudio.App.Models.ExportToolPaths.Ffmpeg, "-v", "error", "-f", "lavfi", "-i", "sine=frequency=330:sample_rate=48000:duration=14",
                "-f", "lavfi", "-i", "anoisesrc=color=white:amplitude=0.05:sample_rate=48000:duration=14:seed=7",
                "-filter_complex", "[0:a]volume=0.4[t];[t][1:a]amix=inputs=2:normalize=0,aformat=channel_layouts=stereo",
                "-c:a", "pcm_s16le", source);
            var started = Stopwatch.StartNew();
            cleaned = await UvrDenoiseService.PrepareAsync(source, 14, CancellationToken.None);
            var seconds = started.Elapsed.TotalSeconds;
            Check(Math.Abs(await DurationAsync(cleaned) - 14) < .01, "Cleaned audio must keep the source duration.");
            var tone = (await BandAsync(source, 330), await BandAsync(cleaned, 330));
            var hiss = (await BandAsync(source, 8000), await BandAsync(cleaned, 8000));
            Console.WriteLine($"UVR on {UvrDenoiseService.Device(source)}: {seconds:0.0}s for 14s · tone {tone.Item1:0.0} → {tone.Item2:0.0} dB · hiss {hiss.Item1:0.0} → {hiss.Item2:0.0} dB");
            // The model damps a steady synthetic sine by a few dB (real speech measured unchanged), so allow that.
            Check(tone.Item2 > tone.Item1 - 8, $"The tone must survive cleaning: {tone}.");
            Check(hiss.Item2 < hiss.Item1 - 10, $"Hiss must be reduced: {hiss}.");
            Check(UvrDenoiseService.CachedPath(source) == cleaned, "The cleaned file must be reused from the cache.");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
            if (cleaned is not null) File.Delete(cleaned);
        }
    }

    private static async Task<double> DurationAsync(string path) => double.Parse((await RunAsync(VideotekaStudio.App.Models.ExportToolPaths.Ffprobe, "-v", "error",
        "-show_entries", "format=duration", "-of", "default=nw=1:nk=1", path)).Trim(), CultureInfo.InvariantCulture);

    private static async Task<double> BandAsync(string path, int frequency)
    {
        // Skip the edges; measure the middle including the chunk overlap around 5.5 s.
        var text = await RunAsync(VideotekaStudio.App.Models.ExportToolPaths.Ffmpeg, "-v", "info", "-hide_banner", "-ss", "1", "-t", "12", "-i", path,
            "-af", $"bandpass=f={frequency}:width_type=q:w=4,bandpass=f={frequency}:width_type=q:w=4,astats=metadata=0:measure_overall=RMS_level",
            "-f", "null", "-");
        var line = text.Split('\n').Last(row => row.Contains("RMS level dB:"));
        var db = line[(line.LastIndexOf(':') + 1)..].Trim();
        return db.Contains("inf") ? -200 : double.Parse(db, CultureInfo.InvariantCulture);
    }
}
