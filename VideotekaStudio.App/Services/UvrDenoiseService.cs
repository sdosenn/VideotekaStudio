using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

// UVR Denoise-Debleed (Mel-Band RoFormer by Gabox), installed by tools/install-uvr-denoise.py.
// The model runs from ONNX on OpenVINO (Intel GPU or CPU) or ONNX Runtime; no PyTorch at run time.
// The model is far from real time on CPU, so each source file is cleaned once, whole, and cached;
// preview and export then read the cleaned file with the same timing as the source.
public static class UvrDenoiseService
{
    private const string Version = "uvr-denoisedebleed-v1";
    private static readonly ConcurrentDictionary<string, Task<string>> Jobs = new();
    private static readonly SemaphoreSlim OneAtATime = new(1);
    private static readonly ConcurrentDictionary<Process, byte> Running = new();
    // A worker that reports nothing for this long has hung (a GPU reset leaves it waiting forever).
    private static readonly TimeSpan Stall = TimeSpan.FromMinutes(10);

    static UvrDenoiseService()
    {
        // A cleaning job must not outlive the app.
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            foreach (var process in Running.Keys)
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        };
    }

    // Media path and fraction done (0–1) of a running job.
    public static event Action<string, double>? ProgressChanged;
    // The export GPU's vendor (Export › GPU): the runner picks its engine for that GPU; null lets it choose.
    public static EncoderVendor? Gpu { get; set; }

    // "GPU" or "CPU" for a running job, once the model is loaded.
    public static string? Device(string path) => Devices.TryGetValue(path, out var device) ? device : null;
    private static readonly ConcurrentDictionary<string, string> Devices = new();

    public static bool IsInstalled =>
        File.Exists(UvrPython) &&
        File.Exists(Path.Combine(ExportToolPaths.UvrDenoise, "uvr.onnx")) &&
        File.Exists(Path.Combine(ExportToolPaths.UvrDenoise, "uvr.bands.npz")) &&
        File.Exists(ExportToolPaths.UvrDenoiseScript);

    // Runs tools/install-uvr-denoise.py for the export GPU; each output line (download progress included) goes to log.
    public static async Task InstallAsync(Action<string> log, CancellationToken token)
    {
        var gpu = Gpu switch { EncoderVendor.Nvidia => "nvidia", EncoderVendor.Amd => "amd", _ => "intel" };
        var start = new ProcessStartInfo(ExportToolPaths.Python) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "-u", ExportToolPaths.UvrInstaller, "--gpu", gpu, "--root", ExportToolPaths.UvrDenoise })
            start.ArgumentList.Add(argument);
        start.Environment["PYTHONIOENCODING"] = "utf-8";
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Python could not be started.");
        var last = new ConcurrentQueue<string>();
        async Task Read(StreamReader reader)
        {
            var line = new StringBuilder();
            var buffer = new char[1];
            while (await reader.ReadAsync(buffer.AsMemory(), CancellationToken.None) > 0)
            {
                if (buffer[0] is not ('\r' or '\n')) { line.Append(buffer[0]); continue; }
                if (line.Length == 0) continue;
                var text = line.ToString();
                line.Clear();
                last.Enqueue(text);
                while (last.Count > 20) last.TryDequeue(out _);
                log(text);
            }
        }
        var readers = Task.WhenAll(Read(process.StandardOutput), Read(process.StandardError));
        try { await process.WaitForExitAsync(token); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }
        await readers;
        if (process.ExitCode != 0 || !IsInstalled)
            throw new InvalidOperationException("UVR installation failed:\n" + string.Join("\n", last));
    }

    private static string UvrPython => OperatingSystem.IsWindows()
        ? Path.Combine(ExportToolPaths.UvrDenoise, "venv", "Scripts", "python.exe")
        : Path.Combine(ExportToolPaths.UvrDenoise, "venv", "bin", "python");

    public static string? CachedPath(string path)
    {
        var output = OutputPath(path);
        return File.Exists(output) ? output : null;
    }

    public static bool IsRunning(string path) => Jobs.TryGetValue(OutputPath(path), out var job) && !job.IsCompleted;

    // Starts (or joins) the job for this file. Cancelling the token stops only this caller's wait:
    // the cleaned file is useful later, so the job itself keeps going.
    public static Task<string> PrepareAsync(string path, double duration, CancellationToken token,
        IProgress<ExportProgress>? progress = null)
    {
        var output = OutputPath(path);
        if (File.Exists(output)) return Task.FromResult(output);
        if (!IsInstalled) throw new InvalidOperationException("UVR Denoise-Debleed is not installed.");
        var job = Jobs.GetOrAdd(output, key => Task.Run(async () =>
        {
            try { return await RunAsync(path, duration, output); }
            finally { Jobs.TryRemove(key, out _); }
        }));
        if (progress is null) return job.WaitAsync(token);
        var stage = new ExportProgressMonitor.Stage(duration, "AI audio denoise", progress, "s");
        stage.Start("Cleaning audio with UVR Denoise-Debleed · stage ETA calculating…");
        void Report(string media, double fraction) { if (media == path) stage.Update(fraction * duration); }
        ProgressChanged += Report;
        return job.WaitAsync(token).ContinueWith(task => { ProgressChanged -= Report; return task; },
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default).Unwrap();
    }

    private static string OutputPath(string path)
    {
        var file = new FileInfo(path);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            Version + "|" + file.FullName + "|" + (file.Exists ? file.Length : 0) + "|" + (file.Exists ? file.LastWriteTimeUtc.Ticks : 0))));
        return Path.Combine(ExportToolPaths.AudioCache, "uvr", key + ".wav");
    }

    private static async Task<string> RunAsync(string path, double duration, string output)
    {
        await OneAtATime.WaitAsync();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            var temporary = output + ".tmp.wav";
            var decoder = Start(ExportToolPaths.Ffmpeg, false, true, "-v", "error", "-nostdin", "-i", path, "-map", "0:a:0", "-vn",
                "-ar", "44100", "-ac", "2", "-f", "f32le", "pipe:1");
            var worker = Start(UvrPython, true, true, Gpu is { } gpu
                ? [ExportToolPaths.UvrDenoiseScript, "--root", ExportToolPaths.UvrDenoise, "--gpu", GpuService.SetupName(gpu)]
                : [ExportToolPaths.UvrDenoiseScript, "--root", ExportToolPaths.UvrDenoise]);
            // 44.1 kHz model output back to the 48 kHz the rest of the audio pipeline uses.
            var encoder = Start(ExportToolPaths.Ffmpeg, true, false, "-v", "error", "-y", "-f", "f32le", "-ar", "44100", "-ac", "2", "-i", "pipe:0",
                "-af", "aresample=48000:resampler=soxr", "-c:a", "pcm_f32le", "-rf64", "auto", temporary);
            try
            {
                var errors = new StringBuilder();
                var lastReport = Stopwatch.StartNew();
                var stalled = false;
                var decoderErrors = decoder.StandardError.ReadToEndAsync();
                var encoderErrors = encoder.StandardError.ReadToEndAsync();
                var workerErrors = Task.Run(async () =>
                {
                    while (await worker.StandardError.ReadLineAsync() is { } line)
                    {
                        lastReport.Restart();
                        if (line.StartsWith("progress ") && double.TryParse(line[9..], CultureInfo.InvariantCulture, out var seconds))
                            ProgressChanged?.Invoke(path, duration > 0 ? Math.Clamp(seconds / duration, 0, 1) : 0);
                        else if (line.StartsWith("device ")) Devices[path] = line[7..].TrimStart().StartsWith("cpu") ? "CPU" : "GPU";
                        else errors.AppendLine(line);
                    }
                });
                // A stage that stops reading has failed and its exit code says why. Stop the stages before it:
                // otherwise the worker blocks on a full pipe and only the stall timer ends the job.
                static void Stop(Process process)
                {
                    try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                }
                static void Close(Stream stream)
                {
                    try { stream.Close(); } catch (IOException) { }
                }
                var feed = Task.Run(async () =>
                {
                    try { await decoder.StandardOutput.BaseStream.CopyToAsync(worker.StandardInput.BaseStream); }
                    catch (IOException) { Stop(decoder); }
                    finally { Close(worker.StandardInput.BaseStream); }
                });
                var drain = Task.Run(async () =>
                {
                    try { await worker.StandardOutput.BaseStream.CopyToAsync(encoder.StandardInput.BaseStream); }
                    catch (IOException) { Stop(worker); Stop(decoder); }
                    finally { Close(encoder.StandardInput.BaseStream); }
                });
                var done = Task.WhenAll(feed, drain, workerErrors, decoder.WaitForExitAsync(), worker.WaitForExitAsync(), encoder.WaitForExitAsync());
                while (await Task.WhenAny(done, Task.Delay(TimeSpan.FromSeconds(30))) != done)
                {
                    if (lastReport.Elapsed < Stall) continue;
                    stalled = true;
                    try { worker.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                    break;
                }
                try { await done; } catch (IOException) when (stalled) { }
                if (stalled)
                    throw new InvalidOperationException($"UVR Denoise-Debleed stopped responding for {Stall.TotalMinutes:0} minutes and was stopped.");
                if (decoder.ExitCode != 0 || worker.ExitCode != 0 || encoder.ExitCode != 0)
                    throw new InvalidOperationException("UVR Denoise-Debleed failed:\n" + await decoderErrors + errors + await encoderErrors);
                File.Move(temporary, output, overwrite: true);
                ProgressChanged?.Invoke(path, 1);
                return output;
            }
            finally
            {
                foreach (var process in new[] { decoder, worker, encoder })
                {
                    try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                    Running.TryRemove(process, out _);
                    process.Dispose();
                }
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
        finally { OneAtATime.Release(); }
    }

    private static Process Start(string executable, bool input, bool output, params string[] arguments)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
            RedirectStandardInput = input, RedirectStandardOutput = output
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        var process = Process.Start(info) ?? throw new InvalidOperationException($"Could not start {Path.GetFileName(executable)}.");
        Running[process] = 0;
        return process;
    }
}
