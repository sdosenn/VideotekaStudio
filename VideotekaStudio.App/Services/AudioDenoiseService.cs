using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

public sealed record ProcessedAudioRange(string Path, double SourceOffset);

public static class AudioDenoiseService
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new();
    public static bool IsEnabled(AudioDenoiseSettings? settings) => settings switch
    {
        { Enabled: true, Method: AudioDenoiseMethod.UvrDenoiseDebleed } => UvrDenoiseService.IsInstalled,
        { Enabled: true, HasProfile: true } => true,
        _ => false
    };

    // Spectral denoise is cheap enough to stream during preview; UVR is played from its cleaned file once ready.
    public static bool StreamsInPreview(AudioDenoiseSettings? settings) =>
        IsEnabled(settings) && settings!.Method == AudioDenoiseMethod.Spectral;

    public static async Task<AudioDenoiseSettings> LearnAsync(string path, double start, double duration,
        AudioDenoiseSettings settings, CancellationToken token)
    {
        duration = Math.Clamp(duration, .25, 10);
        var info = Decode(path, Math.Max(0, start), duration);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not decode noise sample.");
        using var stop = token.Register(() => Kill(process));
        var errors = process.StandardError.ReadToEndAsync(token);
        using var pcm = new MemoryStream();
        await process.StandardOutput.BaseStream.CopyToAsync(pcm, token);
        await process.WaitForExitAsync(token);
        if (process.ExitCode != 0) throw new InvalidOperationException("Noise profile decoding failed: " + await errors);
        var bytes = pcm.ToArray();
        var samples = new float[bytes.Length / sizeof(float)];
        Buffer.BlockCopy(bytes, 0, samples, 0, samples.Length * sizeof(float));
        var power = await Task.Run(() => AudioNoiseReduction.Learn(samples), token);
        return settings with { NoisePower = power, ProfileStart = Math.Max(0, start), ProfileDuration = samples.Length / (48000d * 2) };
    }

    public static async Task<string> GetProcessedPathAsync(string path, double duration, AudioDenoiseSettings? settings,
        CancellationToken token, IProgress<ExportProgress>? progress = null) =>
        await PrepareAsync(path, duration, settings, token, progress, 0, null);

    public static async Task<ProcessedAudioRange> GetProcessedRangeAsync(string path, double mediaDuration,
        double start, double duration, AudioDenoiseSettings? settings, CancellationToken token,
        IProgress<ExportProgress>? progress = null)
    {
        if (!IsEnabled(settings)) return new(path, 0);
        if (settings!.Method == AudioDenoiseMethod.UvrDenoiseDebleed)
            return new(await UvrDenoiseService.PrepareAsync(path, mediaDuration, token, progress), 0);
        // Context keeps the attack/release and FFT windows stable at a trimmed clip edge.
        var first = Math.Max(0, Math.Floor((start - .25) * 48000) / 48000);
        var length = Math.Max(.04, Math.Min(mediaDuration, start + duration + .25) - first);
        return new(await PrepareAsync(path, length, settings, token, progress, first, length), first);
    }

    internal static async Task ProcessPreviewAsync(string path, double start, double duration,
        AudioDenoiseSettings settings, Stream output, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var decoder = Process.Start(Decode(path, start, duration)) ?? throw new InvalidOperationException("Could not start audio decoder.");
        using var stop = token.Register(() => Kill(decoder));
        var errors = decoder.StandardError.ReadToEndAsync();
        try
        {
            await AudioNoiseReduction.ProcessAsync(decoder.StandardOutput.BaseStream, output, settings, token);
            await decoder.WaitForExitAsync(token);
            if (decoder.ExitCode != 0) throw new InvalidOperationException("Audio decoding failed: " + await errors);
        }
        finally { Kill(decoder); }
    }

    private static async Task<string> PrepareAsync(string path, double duration, AudioDenoiseSettings? settings,
        CancellationToken token, IProgress<ExportProgress>? progress, double start, double? length)
    {
        if (!IsEnabled(settings)) return path;
        if (settings!.Method == AudioDenoiseMethod.UvrDenoiseDebleed)
            return await UvrDenoiseService.PrepareAsync(path, duration, token, progress);
        var file = new FileInfo(path);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            "Audacity-DSP-port-v2-preserve-signal|" + start.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "|" + length?.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "|" + file.FullName + "|" + file.Length + "|" + file.LastWriteTimeUtc.Ticks + "|" + JsonSerializer.Serialize(settings))));
        var directory = Path.Combine(ExportToolPaths.AudioCache, key[..2]);
        var output = Path.Combine(directory, key + ".wav");
        if (File.Exists(output)) return output;
        var gate = Gates.GetOrAdd(key, _ => new SemaphoreSlim(1));
        await gate.WaitAsync(token);
        try
        {
            if (File.Exists(output)) return output;
            Directory.CreateDirectory(directory);
            var temporary = output + ".tmp.wav";
            try
            {
                await Task.Run(async () =>
                {
                    var stage = new ExportProgressMonitor.Stage(duration, "Audio noise reduction", progress, "s");
                    stage.Start("Preparing cleaned audio for export · stage ETA calculating…");
                    var encodeInfo = NewProcess(ExportToolPaths.Ffmpeg);
                    encodeInfo.RedirectStandardInput = true;
                    Add(encodeInfo, "-v", "error", "-y", "-f", "f32le", "-ar", "48000", "-ac", "2", "-i", "pipe:0",
                        "-c:a", "pcm_f32le", "-rf64", "auto", temporary);
                    using var decoder = Process.Start(Decode(path, start, length)) ?? throw new InvalidOperationException("Could not start audio decoder.");
                    Process encoder;
                    try { encoder = Process.Start(encodeInfo) ?? throw new InvalidOperationException("Could not start cleaned audio encoder."); }
                    catch { Kill(decoder); throw; }
                    using var encoderLifetime = encoder;
                    using var stop = token.Register(() => { Kill(decoder); Kill(encoder); });
                    var decodeErrors = decoder.StandardError.ReadToEndAsync();
                    var encodeErrors = encoder.StandardError.ReadToEndAsync();
                    try
                    {
                        await AudioNoiseReduction.ProcessAsync(decoder.StandardOutput.BaseStream, encoder.StandardInput.BaseStream,
                            settings!, token, samples => stage.Update(samples / 48000d));
                        encoder.StandardInput.Close();
                        await Task.WhenAll(decoder.WaitForExitAsync(token), encoder.WaitForExitAsync(token));
                        if (decoder.ExitCode != 0 || encoder.ExitCode != 0)
                            throw new InvalidOperationException($"Audio denoise failed:\n{await decodeErrors}\n{await encodeErrors}");
                    }
                    finally { Kill(decoder); Kill(encoder); }
                }, token);
                token.ThrowIfCancellationRequested();
                File.Move(temporary, output, overwrite: true);
                return output;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        finally { gate.Release(); }
    }

    private static ProcessStartInfo Decode(string path, double start = 0, double? duration = null)
    {
        var info = NewProcess(ExportToolPaths.Ffmpeg); info.RedirectStandardOutput = true;
        Add(info, "-v", "error", "-ss", Hqdn3dService.Format(start), "-i", path, "-map", "0:a:0", "-vn");
        if (duration is not null) Add(info, "-t", Hqdn3dService.Format(duration.Value));
        Add(info, "-ar", "48000", "-ac", "2", "-f", "f32le", "pipe:1");
        return info;
    }
    private static ProcessStartInfo NewProcess(string executable) => new(executable)
    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
    private static void Add(ProcessStartInfo info, params string[] arguments) { foreach (var arg in arguments) info.ArgumentList.Add(arg); }
    private static void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
    }
}
