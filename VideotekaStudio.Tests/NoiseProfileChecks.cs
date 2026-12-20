using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

internal static class NoiseProfileChecks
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
        var profile = """{"version":1,"bits":10,"planes":[[{"scale":1,"block":16,"sigma":9.5,"count":0,"patches":""}]]}""";
        var id = NoiseProfileService.Store(profile);
        Check(id == NoiseProfileService.Store(profile) && NoiseProfileService.Load(id) == profile && NoiseProfileService.HasProfile(id) &&
              NoiseProfileService.Sigma(id) is [9.5], "Noise profiles must be stored once by content and read back.");
        Check(!NoiseProfileService.HasProfile(null) && !NoiseProfileService.HasProfile(new string('0', 64)), "A missing profile is not a profile.");
        Check(Hqdn3dService.Effective(Hqdn3dPreset.NoiseProfile, null) == Hqdn3dPreset.Off &&
              Hqdn3dService.Effective(Hqdn3dPreset.NoiseProfile, id) == Hqdn3dPreset.NoiseProfile,
            "The noise profile denoise without a profile must export unfiltered.");
        // Projects saved with the removed Neat Video option (Denoise 8) still load, unfiltered; the noise profile keeps 9.
        var old = System.Text.Json.JsonSerializer.Deserialize<ProjectDocument>(
            "{\"Version\":25,\"NeatVideoSettings\":{\"a\":\"b\"},\"TimelineClips\":[{\"SourcePath\":\"a.mkv\",\"Denoise\":8,\"NeatVideo\":\"a\"},{\"SourcePath\":\"b.mkv\",\"Denoise\":9}]}")!;
        Check(Hqdn3dService.Normalize(old.TimelineClips[0].Denoise) == Hqdn3dPreset.Off && old.TimelineClips[1].Denoise == Hqdn3dPreset.NoiseProfile,
            "Old projects must load: Neat Video clips unfiltered, noise profile clips unchanged.");
        Check(Hqdn3dService.NeedsPreparation(Hqdn3dPreset.NoiseProfile) && Hqdn3dService.PlaybackProxy(Hqdn3dPreset.NoiseProfile) == Hqdn3dPreset.Off,
            "The noise profile denoise runs when paused and on export; playback shows the original.");
        var saved = JsonSerializer.Deserialize<ProjectDocument>(JsonSerializer.Serialize(new ProjectDocument
        {
            TimelineClips = [new() { SourcePath = "a.mkv", Denoise = Hqdn3dPreset.NoiseProfile, NoiseProfile = id }],
            NoiseProfiles = new() { [id] = profile }
        }))!;
        Check(saved is { Version: 25 } && saved.TimelineClips[0] is { Denoise: Hqdn3dPreset.NoiseProfile } clip && clip.NoiseProfile == id &&
              saved.NoiseProfiles![id] == profile, "The noise profile must be saved with the project.");
        if (integration) await RenderAsync();
        Console.WriteLine("PASS: Noise profile denoise: profile store, project save" +
            (integration ? ", measurement and field-safe render that removes noise." : "."));
    }

    private static async Task RenderAsync()
    {
        Check(NoiseProfileService.IsInstalled, "The noise profile denoise needs DFTTest: tools/setup.py");
        var directory = Path.Combine(Path.GetTempPath(), $"videoteka-noise-profile-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var clean = Path.Combine(directory, "clean.mkv");
            var source = Path.Combine(directory, "tape.mkv");
            await RunAsync(VideotekaStudio.App.Models.ExportToolPaths.Ffmpeg, "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=720x576:rate=25:duration=2",
                "-vf", "format=yuv422p10le,setfield=tff", "-c:v", "ffv1", "-level", "3", clean);
            await RunAsync(VideotekaStudio.App.Models.ExportToolPaths.Ffmpeg, "-v", "error", "-i", clean, "-vf", "noise=alls=14:allf=t,format=yuv422p10le,setfield=tff",
                "-c:v", "ffv1", "-level", "3", source);
            var media = await new FfprobeService().ProbeAsync(source, CancellationToken.None);
            var id = await NoiseProfileService.MeasureAsync(media, 1, CancellationToken.None);
            var sigma = NoiseProfileService.Sigma(id);
            // noise=alls=14 adds uniform noise of +-14 (8-bit): sigma 14 / sqrt(3) = 8.1, minus clipping.
            Check(sigma.Length == 3 && sigma.All(value => value is > 4 and < 12), $"The measured noise must match the added noise: {string.Join(", ", sigma)}.");
            var started = Stopwatch.StartNew();
            var output = await Hqdn3dService.PrepareAsync(media, .4, .8, Hqdn3dPreset.NoiseProfile, Path.Combine(directory, "out.mkv"),
                CancellationToken.None, new ExportSettings { NoiseProfile = id });
            var seconds = started.Elapsed.TotalSeconds;
            var stream = await RunAsync(VideotekaStudio.App.Models.ExportToolPaths.Ffprobe, "-v", "error", "-count_frames", "-select_streams", "v:0", "-show_entries",
                "stream=nb_read_frames,pix_fmt,field_order", "-of", "default=nw=1", output.Path);
            Check(stream.Contains("nb_read_frames=20") && stream.Contains("pix_fmt=yuv422p10le") &&
                  (stream.Contains("field_order=tt") || stream.Contains("field_order=tb")),
                $"The denoised clip must keep 20 frames, 10-bit 4:2:2 and top field first: {stream}");
            var before = await PsnrAsync(source, clean, 10, fromStart: true);
            var after = await PsnrAsync(output.Path, clean, 10);
            Console.WriteLine($"Noise profile denoise: {seconds:0.0}s for 20 frames · PSNR to clean picture {before:0.0} → {after:0.0} dB");
            Check(after > before + 4, $"The noise profile denoise must remove noise: {before:0.0} → {after:0.0} dB.");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static async Task<double> PsnrAsync(string path, string reference, int referenceFirst, bool fromStart = false)
    {
        var text = await RunAsync(VideotekaStudio.App.Models.ExportToolPaths.Ffmpeg, "-hide_banner", "-i", path, "-i", reference, "-lavfi",
            $"[0:v]{(fromStart ? $"trim=start_frame={referenceFirst}:end_frame={referenceFirst + 20}," : "")}setpts=PTS-STARTPTS[a];" +
            $"[1:v]trim=start_frame={referenceFirst}:end_frame={referenceFirst + 20},setpts=PTS-STARTPTS[b];[a][b]psnr",
            "-f", "null", "-");
        var value = text[(text.LastIndexOf("average:", StringComparison.Ordinal) + 8)..].Split(' ')[0];
        return value == "inf" ? 100 : double.Parse(value, CultureInfo.InvariantCulture);
    }
}
