using System.Diagnostics;
using System.Globalization;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

// Video and audio originate in the same capture process. Only video passes
// through the line processor; audio is muxed unchanged after finalization.
internal sealed class SoftwareLineTbcCapture : IAsyncDisposable
{
    private readonly Process _capture;
    private readonly Process _encoder;
    private readonly Task<string> _captureErrors;
    private readonly Task<string> _encoderErrors;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly SoftwareLineTbc _processor;
    private readonly string _outputPath;
    private readonly string? _audioPath;
    private readonly Task _pump;
    private Exception? _pumpError;
    private int _frames;
    private bool _stopped;

    public event EventHandler<CapturePreviewFrame>? FrameReady;
    public bool ProcessExited => !_stopped && (_capture.HasExited || _encoder.HasExited || _pump.IsCompleted);
    public void ResetReference() => _processor.ResetReference();

    private SoftwareLineTbcCapture(Process capture, Process encoder, CaptureVideoMode mode,
        string outputPath, string? audioPath, SoftwareLineTbc processor)
    {
        _capture = capture;
        _encoder = encoder;
        _outputPath = outputPath;
        _audioPath = audioPath;
        _processor = processor;
        _captureErrors = capture.StandardError.ReadToEndAsync();
        _encoderErrors = encoder.StandardError.ReadToEndAsync();
        _pump = PumpAsync(mode);
    }

    internal static SoftwareLineTbcCapture Start(CaptureVideoInput video, CaptureVideoMode mode,
        CaptureAudioInput audio, string outputPath, double gainDb, LineTbcSettings settings,
        LineTbcReference? reference = null, Action<ProcessStartInfo>? videoInput = null,
        Action<ProcessStartInfo>? audioInput = null)
    {
        var processor = new SoftwareLineTbc(settings);
        if (reference is not null && reference.Width == mode.Width && reference.Height == mode.Height)
            processor.UseReference(reference);
        var audioPath = audio.IsNone ? null : outputPath + ".line-tbc-audio.mka";
        var encoderInfo = LiveCaptureSession.NewFfmpegProcess(recording: true);
        LiveCaptureSession.Add(encoderInfo, "-nostdin", "-hide_banner", "-loglevel", "error", "-y",
            "-fpsprobesize", "0", "-analyzeduration", "1", "-probesize", "32",
            "-f", "rawvideo", "-pixel_format", "bgra", "-video_size", $"{mode.Width}x{mode.Height}",
            "-framerate", mode.FfmpegFps, "-i", "pipe:0", "-an",
            "-c:v", "ffv1", "-level", "3", "-coder", "1", "-context", "1", "-g", "1", "-slicecrc", "1", "-pix_fmt", "bgr0");
        if (mode.Interlaced) LiveCaptureSession.Add(encoderInfo, "-vf", "setfield=tff", "-field_order", "tt");
        LiveCaptureSession.Add(encoderInfo, "-f", "matroska", outputPath);
        var captureInfo = LiveCaptureSession.NewFfmpegProcess(recording: true);
        LiveCaptureSession.Add(captureInfo, "-hide_banner", "-loglevel", "error", "-y");
        if (!mode.CopyVideo) LiveCaptureSession.Add(captureInfo, "-fpsprobesize", "0", "-analyzeduration", "1", "-probesize", "32");
        if (videoInput is null) LiveCaptureSession.AddVideoInput(captureInfo, video, mode);
        else videoInput(captureInfo);
        if (!audio.IsNone)
        {
            if (audioInput is null)
                LiveCaptureSession.Add(captureInfo, "-thread_queue_size", "1024", "-f", "pulse", "-i", audio.Name);
            else audioInput(captureInfo);
        }
        LiveCaptureSession.Add(captureInfo, "-map", "0:v:0", "-an", "-vf", "format=bgra",
            "-r", mode.FfmpegFps, "-fps_mode", "cfr", "-c:v", "rawvideo", "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1");
        if (audioPath is not null)
            LiveCaptureSession.Add(captureInfo, "-map", "1:a:0", "-vn", "-af",
                $"aresample=async=1000:first_pts=0,volume={LiveCaptureSession.ClampInputGain(gainDb).ToString("0.0", CultureInfo.InvariantCulture)}dB",
                "-c:a", "pcm_s16le", "-f", "matroska", audioPath);
        Process? encoder = null;
        Process? capture = null;
        try
        {
            encoder = Process.Start(encoderInfo) ?? throw new InvalidOperationException("Line TBC encoder could not start.");
            // The raw-video consumer has no stdout payload.
            _ = encoder.StandardOutput.ReadToEndAsync();
            capture = Process.Start(captureInfo) ?? throw new InvalidOperationException("Line TBC capture could not start.");
            return new SoftwareLineTbcCapture(capture, encoder, mode, outputPath, audioPath, processor);
        }
        catch
        {
            Kill(capture);
            Kill(encoder);
            capture?.Dispose();
            encoder?.Dispose();
            throw;
        }
    }

    private async Task PumpAsync(CaptureVideoMode mode)
    {
        try
        {
            while (!_cancellation.IsCancellationRequested)
            {
                var pixels = new byte[checked(mode.Width * mode.Height * 4)];
                if (!await LiveCaptureSession.ReadExactlyAsync(_capture.StandardOutput.BaseStream, pixels, _cancellation.Token)) break;
                var statistics = _processor.ProcessBgra(pixels, mode.Width, mode.Height);
                await _encoder.StandardInput.BaseStream.WriteAsync(pixels, _cancellation.Token);
                _frames++;
                FrameReady?.Invoke(this, new CapturePreviewFrame(pixels, mode.Width, mode.Height, statistics));
            }
        }
        catch (OperationCanceledException) when (_cancellation.IsCancellationRequested) { }
        catch (Exception exception)
        {
            _pumpError = exception;
            Kill(_capture);
        }
        finally
        {
            try { _encoder.StandardInput.Close(); }
            catch (IOException) { }
        }
    }

    public async Task<string> StopAsync()
    {
        if (_stopped) return string.Empty;
        try
        {
            if (!_capture.HasExited)
            {
                try
                {
                    await _capture.StandardInput.WriteLineAsync("q");
                    await _capture.StandardInput.FlushAsync();
                }
                catch (IOException) { }
            }
            await WaitForExitAsync(_capture);
            try { await _pump.WaitAsync(TimeSpan.FromSeconds(15)); }
            catch (TimeoutException)
            {
                _cancellation.Cancel();
                Kill(_encoder);
                await _pump;
                throw new InvalidOperationException("Line TBC recording could not drain its video frames.");
            }
            await WaitForExitAsync(_encoder);
            var errors = (await _captureErrors + "\n" + await _encoderErrors).Trim();
            if (_capture.ExitCode != 0 || _encoder.ExitCode != 0 || _pumpError is not null || _frames == 0)
                throw new InvalidOperationException($"Line TBC recording failed: {_pumpError?.Message} {errors}".Trim());
            if (_audioPath is not null) await MuxAudioAsync();
            return errors;
        }
        finally
        {
            _stopped = true;
            _cancellation.Cancel();
            Kill(_capture);
            Kill(_encoder);
            _capture.Dispose();
            _encoder.Dispose();
            _cancellation.Dispose();
        }
    }

    private async Task MuxAudioAsync()
    {
        var muxedPath = _outputPath + ".mux.mkv";
        var info = LiveCaptureSession.NewFfmpegProcess(recording: false);
        LiveCaptureSession.Add(info, "-nostdin", "-hide_banner", "-loglevel", "error", "-y", "-i", _outputPath,
            "-i", _audioPath!, "-map", "0:v:0", "-map", "1:a:0", "-c", "copy", "-shortest", "-f", "matroska", muxedPath);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Capture audio mux could not start.");
        var errors = process.StandardError.ReadToEndAsync();
        _ = process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
        {
            try { File.Delete(muxedPath); } catch (IOException) { }
            throw new InvalidOperationException($"Capture audio mux failed; video and audio remain in the temporary folder: {await errors}");
        }
        File.Move(muxedPath, _outputPath, overwrite: true);
        try { File.Delete(_audioPath!); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        { Debug.WriteLine($"Temporary capture audio could not be removed: {exception.Message}"); }
    }

    private static async Task WaitForExitAsync(Process process)
    {
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15)); }
        catch (TimeoutException) { Kill(process); await process.WaitForExitAsync(); }
    }

    private static void Kill(Process? process)
    {
        if (process is null) return;
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
    }

    public async ValueTask DisposeAsync() { if (!_stopped) await StopAsync(); }
}
