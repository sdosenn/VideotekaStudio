using System.Diagnostics;
using System.Globalization;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

public static class Hqdn3dService
{
    public static Hqdn3dPreset Normalize(Hqdn3dPreset preset) => Enum.IsDefined(preset) ? preset : Hqdn3dPreset.Off;
    public static bool IsInterlaced(string fieldOrder) => fieldOrder is "tt" or "tb" or "bb" or "bt";
    public static bool BottomFirst(string fieldOrder) => fieldOrder is "bb" or "bt";
    public static bool IsMotion(Hqdn3dPreset preset) => preset is Hqdn3dPreset.MotionLight or Hqdn3dPreset.MotionMedium or Hqdn3dPreset.MotionStrong or Hqdn3dPreset.RfStrong or Hqdn3dPreset.NoiseProfile;
    // Presets rendered into a lossless video first: shown in full quality only when paused and on export.
    public static bool NeedsPreparation(Hqdn3dPreset preset) => IsMotion(preset);
    // The noise profile denoise without a profile leaves the clip unfiltered.
    public static Hqdn3dPreset Effective(Hqdn3dPreset preset, string? noiseProfile) => preset switch
    {
        Hqdn3dPreset.NoiseProfile when !NoiseProfileService.HasProfile(noiseProfile) => Hqdn3dPreset.Off,
        _ => Normalize(preset)
    };
    public static Hqdn3dPreset PlaybackProxy(Hqdn3dPreset preset) => preset switch
    {
        Hqdn3dPreset.NoiseProfile => Hqdn3dPreset.Off,
        Hqdn3dPreset.MotionLight => Hqdn3dPreset.Light,
        Hqdn3dPreset.MotionMedium => Hqdn3dPreset.Medium,
        Hqdn3dPreset.MotionStrong => Hqdn3dPreset.Strong,
        Hqdn3dPreset.RfStrong => Hqdn3dPreset.Strong,
        _ => preset
    };
    public static string Name(Hqdn3dPreset preset) => preset == Hqdn3dPreset.NoiseProfile ? "Noise profile denoise" : preset == Hqdn3dPreset.RfStrong ? "RF motion + spectral denoise" : IsMotion(preset) ? "SMDegrain motion denoise" : "HQDN3D denoise";
    public static string Filter(Hqdn3dPreset preset, string fieldOrder)
    {
        if (NeedsPreparation(preset)) throw new InvalidOperationException("Motion denoise requires VapourSynth preparation. Use PlaybackProxy for fast playback.");
        var strength = Normalize(preset) switch
        {
            Hqdn3dPreset.Light => "2:1.5:3:2.25",
            Hqdn3dPreset.Medium => "4:3:6:4.5",
            Hqdn3dPreset.Strong => "6:4.5:9:6.75",
            _ => null
        };
        if (strength is null) return "null";
        var denoise = $"hqdn3d={strength}";
        if (!IsInterlaced(fieldOrder)) return denoise;
        // Each field parity has its own spatial and temporal history. Never filter across alternating lines.
        var bottom = BottomFirst(fieldOrder);
        return $"setfield={(bottom ? "bff" : "tff")},separatefields,split=2[even][odd];" +
            $"[even]select='not(mod(n,2))',{denoise}[filtered_even];" +
            $"[odd]select='mod(n,2)',{denoise}[filtered_odd];" +
            $"[filtered_even][filtered_odd]interleave,weave=first_field={(bottom ? "bottom" : "top")},setfield={(bottom ? "bff" : "tff")}";
    }

    internal static async Task<MediaInfo> PrepareAsync(MediaInfo media, double start, double duration,
        Hqdn3dPreset preset, string outputPath, CancellationToken token, ExportSettings? tools = null,
        IProgress<ExportProgress>? progress = null, bool allowDirectSource = false)
    {
        token.ThrowIfCancellationRequested();
        if (IsMotion(preset)) return await MotionDenoiseService.PrepareAsync(media, start, duration, preset, outputPath, token, tools, progress, allowDirectSource);
        var seek = Math.Max(0, start - .5);
        var warmup = start - seek;
        var info = new ProcessStartInfo(ExportToolPaths.Ffmpeg)
        {
            UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true
        };
        foreach (var argument in new[]
        {
            "-hide_banner", "-loglevel", "error", "-y", "-ss", Format(seek), "-i", media.Path,
            "-map", "0:v:0", "-an", "-t", Format(duration), "-vf",
            Filter(preset, media.FieldOrder) + $",trim=start={Format(warmup)},setpts=PTS-STARTPTS",
            "-r", Format(media.FramesPerSecond), "-c:v", "ffv1", "-level", "3", "-fps_mode", "cfr", outputPath
        }) info.ArgumentList.Add(argument);
        ExportProgressMonitor.EnableFfmpeg(info);
        var stage = new ExportProgressMonitor.Stage(Math.Max(1, Math.Ceiling(duration * media.FramesPerSecond)), Name(preset), progress);
        stage.Start();
        using var process = Process.Start(info) ?? throw new InvalidOperationException("FFmpeg denoise could not be started.");
        using var registration = token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
        });
        var errors = process.StandardError.ReadToEndAsync(token);
        var updates = ExportProgressMonitor.ReadFfmpegAsync(process.StandardOutput, stage, token);
        await Task.WhenAll(process.WaitForExitAsync(token), updates);
        if (process.ExitCode != 0) throw new InvalidOperationException($"HQDN3D preparation failed: {await errors}");
        return await new FfprobeService().ProbeAsync(outputPath, token);
    }

    internal static string Format(double value) => value.ToString("0.########", CultureInfo.InvariantCulture);
}
