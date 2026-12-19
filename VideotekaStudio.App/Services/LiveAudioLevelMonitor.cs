using System.Buffers.Binary;
using System.Diagnostics;

using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

public sealed record CaptureAudioLevels(double Left, double Right);

// Reads the selected PulseAudio/PipeWire (Windows: DirectShow) source alongside preview and recording;
// sources accept several readers.
public sealed class LiveAudioLevelMonitor : IDisposable
{
    public const int SampleRate = 48000;
    private const int BlockFrames = SampleRate / 20;

    private Process? _process;
    private CancellationTokenSource? _cancellation;

    public event EventHandler<CaptureAudioLevels>? LevelsReady;

    public void Start(string sourceName)
    {
        Stop();
        var info = new ProcessStartInfo(ExportToolPaths.Ffmpeg)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        // 20 ms blocks from the source, so the meter follows the input closely.
        var input = OperatingSystem.IsWindows()
            ? new[] { "-f", "dshow", "-audio_buffer_size", "20", "-i", $"audio={sourceName}" }
            : ["-f", "pulse", "-fragment_size", "3840", "-i", sourceName];
        foreach (var argument in new[] { "-nostdin", "-hide_banner", "-loglevel", "error", "-fflags", "nobuffer" }
            .Concat(input).Concat(["-ac", "2", "-ar", SampleRate.ToString(), "-f", "s16le", "pipe:1"]))
            info.ArgumentList.Add(argument);
        _process = Process.Start(info) ?? throw new InvalidOperationException("FFmpeg level meter could not be started.");
        _ = _process.StandardError.ReadToEndAsync();
        _cancellation = new CancellationTokenSource();
        _ = ReadAsync(_process.StandardOutput.BaseStream, _cancellation.Token);
    }

    public void Stop()
    {
        _cancellation?.Cancel();
        _cancellation?.Dispose();
        _cancellation = null;
        if (_process is null) return;
        try
        {
            if (!_process.HasExited) _process.Kill(entireProcessTree: true);
        }
        catch
        {
        }
        _process.Dispose();
        _process = null;
    }

    public void Dispose() => Stop();

    // Peak amplitude per channel (0..1) of interleaved 16-bit stereo samples.
    internal static CaptureAudioLevels Peaks(ReadOnlySpan<byte> samples)
    {
        var left = 0;
        var right = 0;
        for (var offset = 0; offset + 3 < samples.Length; offset += 4)
        {
            left = Math.Max(left, Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(samples[offset..])));
            right = Math.Max(right, Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(samples[(offset + 2)..])));
        }
        return new CaptureAudioLevels(left / 32768d, right / 32768d);
    }

    private async Task ReadAsync(Stream stream, CancellationToken token)
    {
        var buffer = new byte[BlockFrames * 4];
        try
        {
            while (!token.IsCancellationRequested)
            {
                var filled = 0;
                while (filled < buffer.Length)
                {
                    var read = await stream.ReadAsync(buffer.AsMemory(filled), token);
                    if (read == 0) return;
                    filled += read;
                }
                LevelsReady?.Invoke(this, Peaks(buffer));
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or ObjectDisposedException)
        {
        }
    }
}
