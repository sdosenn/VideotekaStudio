using System.Diagnostics;
using System.Globalization;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

public sealed record CapturePreviewFrame(byte[] Pixels, int Width, int Height, LineTbcStatistics? LineTbc = null);

public sealed class LiveCaptureSession : IAsyncDisposable
{
    public const int MaxPreviewWidth = 480;
    public const int MaxPreviewHeight = 270;
    public const double MinimumInputGainDb = -36;
    public const double MaximumInputGainDb = 20;

    private Process? _process;
    private CancellationTokenSource? _readerCancellation;
    private Task? _readerTask;
    private Task<string>? _errorTask;
    private bool _recording;
    private SoftwareLineTbc? _lineTbcProcessor;
    private SoftwareLineTbcCapture? _lineTbcCapture;

    public event EventHandler<CapturePreviewFrame>? FrameReady;
    public bool IsRecording => _recording;
    public bool ProcessExited => _lineTbcCapture?.ProcessExited ?? _process is { HasExited: true };

    public void ResetLineTbcReference()
    {
        if (_lineTbcCapture is not null) _lineTbcCapture.ResetReference();
        else _lineTbcProcessor?.ResetReference();
    }

    public static double ClampInputGain(double gainDb) =>
        double.IsFinite(gainDb) ? Math.Clamp(gainDb, MinimumInputGainDb, MaximumInputGainDb) : 0;

    public static (int Width, int Height) PreviewSize(CaptureVideoMode mode)
    {
        var scale = Math.Min(MaxPreviewWidth / (double)mode.Width, MaxPreviewHeight / (double)mode.Height);
        return (Math.Max(2, (int)Math.Floor(mode.Width * scale / 2) * 2),
            Math.Max(2, (int)Math.Floor(mode.Height * scale / 2) * 2));
    }

    public async Task StartPreviewAsync(CaptureVideoInput video, CaptureVideoMode mode, LineTbcSettings? lineTbc = null)
    {
        if (_recording) throw new InvalidOperationException("Stop recording before changing the capture preview.");
        await StopPreviewAsync();
        var info = NewFfmpegProcess(recording: false);
        var (width, height) = PreviewSize(mode);
        _lineTbcProcessor = lineTbc is { Enabled: true } ? new SoftwareLineTbc(lineTbc) : null;
        if (_lineTbcProcessor is not null) (width, height) = (mode.Width, mode.Height);
        Add(info, "-nostdin", "-hide_banner", "-loglevel", "error", "-fflags", "nobuffer");
        if (_lineTbcProcessor is not null && !mode.CopyVideo)
            Add(info, "-fpsprobesize", "0", "-analyzeduration", "1", "-probesize", "32");
        AddVideoInput(info, video, mode);
        AddPreviewOutput(info, width, height);
        await StartAsync(info, recording: false, width, height);
    }

    public async Task StartRecordingAsync(CaptureVideoInput video, CaptureVideoMode mode, CaptureAudioInput audio,
        string outputPath, double inputGainDb, LineTbcSettings? lineTbc = null)
    {
        if (_recording) throw new InvalidOperationException("A recording is already in progress.");
        await StopPreviewAsync();
        if (lineTbc is { Enabled: true })
        {
            _lineTbcCapture = SoftwareLineTbcCapture.Start(video, mode, audio, outputPath, inputGainDb,
                lineTbc, _lineTbcProcessor?.GetReference());
            _lineTbcCapture.FrameReady += (_, frame) => FrameReady?.Invoke(this, frame);
            _recording = true;
            return;
        }
        var info = NewFfmpegProcess(recording: true);
        var (width, height) = PreviewSize(mode);
        Add(info, "-hide_banner", "-loglevel", "error", "-y");
        // Linux: VAAPI on the Intel or AMD render device; NVIDIA has no VAAPI encoder and uses NVENC.
        var vendor = ExportToolPaths.VendorOf(ExportToolPaths.Encoder);
        var vaapi = !OperatingSystem.IsWindows() && vendor != EncoderVendor.Nvidia;
        if (!mode.CopyVideo && vaapi)
        {
            var vendorId = vendor == EncoderVendor.Amd ? "0x1002" : "0x8086";
            var renderDevice = Directory.Exists("/dev/dri")
                ? Directory.GetFiles("/dev/dri", "renderD*").OrderBy(path => path, StringComparer.Ordinal)
                    .FirstOrDefault(path =>
                    {
                        var vendorPath = Path.Combine("/sys/class/drm", Path.GetFileName(path), "device/vendor");
                        return File.Exists(vendorPath) &&
                            File.ReadAllText(vendorPath).Trim().Equals(vendorId, StringComparison.OrdinalIgnoreCase);
                    })
                : null;
            if (renderDevice is null)
                throw new InvalidOperationException(
                    $"An {(vendor == EncoderVendor.Amd ? "AMD" : "Intel")} render device is required for raw V4L2 capture.");
            Add(info, "-vaapi_device", renderDevice);
        }
        AddVideoInput(info, video, mode);
        if (!audio.IsNone) AddAudioInput(info, audio);

        Add(info, "-map", "0:v:0");
        if (!audio.IsNone) Add(info, "-map", "1:a:0");
        if (mode.CopyVideo) Add(info, "-c:v", "copy");
        else if (!vaapi) Add(info, GpuRawVideoEncoder(vendor));
        else Add(info, "-vf", "format=nv12,hwupload", "-c:v", "h264_vaapi", "-qp", "20");
        if (!audio.IsNone)
        {
            Add(info, "-af", $"aresample=async=1000,volume={ClampInputGain(inputGainDb).ToString("0.0", CultureInfo.InvariantCulture)}dB");
            Add(info, "-c:a", "pcm_s16le");
        }
        Add(info, "-f", "matroska", outputPath);
        AddPreviewOutput(info, width, height);
        await StartAsync(info, recording: true, width, height);
    }

    public async Task<string> StopRecordingAsync()
    {
        if (_lineTbcCapture is { } capture)
        {
            try { return await capture.StopAsync(); }
            finally { _lineTbcCapture = null; _recording = false; }
        }
        if (!_recording || _process is null) throw new InvalidOperationException("No recording is in progress.");
        var process = _process;
        try
        {
            if (!process.HasExited)
            {
                try
                {
                    await process.StandardInput.WriteLineAsync("q");
                    await process.StandardInput.FlushAsync();
                }
                catch (IOException)
                {
                }
                var waitTask = process.WaitForExitAsync();
                if (await Task.WhenAny(waitTask, Task.Delay(TimeSpan.FromSeconds(15))) != waitTask)
                    process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
            if (_readerTask is not null) await _readerTask;
            var error = _errorTask is null ? string.Empty : await _errorTask;
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"Capture stopped with exit code {process.ExitCode}: {error.Trim()}");
            return error;
        }
        finally
        {
            ClearProcess();
        }
    }

    public async Task<string?> StopPreviewAsync()
    {
        if (_process is null || _recording) return null;
        var process = _process;
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            _readerCancellation?.Cancel();
            if (_readerTask is not null)
            {
                try { await _readerTask; }
                catch (OperationCanceledException) { }
            }
            await process.WaitForExitAsync();
            return _errorTask is null ? null : await _errorTask;
        }
        finally
        {
            ClearProcess();
        }
    }

    // Windows releases a DirectShow device a moment after its last reader exits: going from preview to recording
    // (or back, or to another mode) at once fails with "Could not run graph", so wait and open it again.
    private async Task StartAsync(ProcessStartInfo info, bool recording, int width, int height)
    {
        for (var attempt = 1; ; attempt++)
        {
            Start(info, recording, width, height);
            if (!OperatingSystem.IsWindows() || attempt == 8) return;
            var exited = _process!.WaitForExitAsync();
            if (await Task.WhenAny(exited, Task.Delay(TimeSpan.FromSeconds(1.2))) != exited) return;
            if (!(await _errorTask!).Contains("Could not run graph", StringComparison.OrdinalIgnoreCase)) return;
            if (_readerTask is not null) await _readerTask;
            ClearProcess();
            await Task.Delay(500);
        }
    }

    private void Start(ProcessStartInfo info, bool recording, int width, int height)
    {
        var process = Process.Start(info) ?? throw new InvalidOperationException("FFmpeg live capture could not be started.");
        _process = process;
        _recording = recording;
        _readerCancellation = new CancellationTokenSource();
        _errorTask = process.StandardError.ReadToEndAsync();
        _readerTask = PumpFramesAsync(process, width, height, _readerCancellation.Token);
    }

    private async Task PumpFramesAsync(Process process, int width, int height, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var frame = new byte[width * height * 4];
                if (!await ReadExactlyAsync(process.StandardOutput.BaseStream, frame, token)) break;
                var statistics = _lineTbcProcessor?.ProcessBgra(frame, width, height);
                FrameReady?.Invoke(this, new CapturePreviewFrame(frame, width, height, statistics));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
    }

    internal static async Task<bool> ReadExactlyAsync(Stream stream, byte[] frame, CancellationToken token)
    {
        var offset = 0;
        while (offset < frame.Length)
        {
            var count = await stream.ReadAsync(frame.AsMemory(offset), token);
            if (count == 0) return false;
            offset += count;
        }
        return true;
    }

    internal static ProcessStartInfo NewFfmpegProcess(bool recording) => new(ExportToolPaths.Ffmpeg)
    {
        RedirectStandardInput = recording,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        CreateNoWindow = true
    };

    // H.264 at constant QP 20 (as VAAPI on Linux) on the GPU whose encoder tools/setup.py installed:
    // every vendor on Windows, NVIDIA on Linux.
    internal static string[] GpuRawVideoEncoder(EncoderVendor vendor) => vendor switch
    {
        EncoderVendor.Nvidia => ["-vf", "format=nv12", "-c:v", "h264_nvenc", "-rc", "constqp", "-qp", "20"],
        EncoderVendor.Amd => ["-vf", "format=nv12", "-c:v", "h264_amf", "-rc", "cqp", "-qp_i", "20", "-qp_p", "20"],
        _ => ["-vf", "format=nv12", "-c:v", "h264_qsv", "-q:v", "20"]
    };

    public static string RawRecordingLabel
    {
        get
        {
            var vendor = ExportToolPaths.VendorOf(ExportToolPaths.Encoder);
            return vendor == EncoderVendor.Nvidia || OperatingSystem.IsWindows()
                ? $"{ExportToolPaths.EncoderLabel(vendor)} H.264"
                : $"{(vendor == EncoderVendor.Amd ? "AMD" : "Intel")} VAAPI H.264";
        }
    }

    // PipeWire/PulseAudio on Linux, DirectShow on Windows; sources accept several readers on both.
    internal static void AddAudioInput(ProcessStartInfo info, CaptureAudioInput audio)
    {
        if (OperatingSystem.IsWindows()) Add(info, "-f", "dshow", "-audio_buffer_size", "50", "-i", $"audio={audio.Name}");
        else Add(info, "-thread_queue_size", "1024", "-f", "pulse", "-i", audio.Name);
    }

    internal static void AddVideoInput(ProcessStartInfo info, CaptureVideoInput video, CaptureVideoMode mode)
    {
        if (OperatingSystem.IsWindows())
        {
            // Compressed modes are chosen with -vcodec, raw ones with -pixel_format; -rtbufsize keeps raw HD
            // from overflowing DirectShow's small default buffer. (FFmpeg 9 has no input -thread_queue_size.)
            // Frames are timed by the system clock, like the audio: a USB grabber (18ec:5555) delivering PAL's
            // 25 fps stamped its frames 33 ms apart, so recordings fell 1.2 s behind the sound every 20 s.
            Add(info, "-f", "dshow", "-rtbufsize", "256M", "-use_video_device_timestamps", "0",
                mode.CopyVideo ? "-vcodec" : "-pixel_format", mode.FfmpegFormat,
                "-video_size", $"{mode.Width}x{mode.Height}", "-framerate", mode.FfmpegFps, "-i", $"video={video.Path}");
            return;
        }
        Add(info, "-thread_queue_size", "1024", "-f", "v4l2", "-input_format", mode.FfmpegFormat,
            "-video_size", $"{mode.Width}x{mode.Height}", "-framerate", mode.FfmpegFps);
        Add(info, "-i", video.Path);
    }

    // Windows: every captured frame once, as it arrives. Raw output would otherwise be held to the nominal rate,
    // duplicating or dropping frames whenever the device runs slower or faster, which showed as a jerk every few seconds.
    private static void AddPreviewOutput(ProcessStartInfo info, int width, int height)
    {
        Add(info, "-map", "0:v:0", "-vf", $"scale={width}:{height},format=bgra");
        if (OperatingSystem.IsWindows()) Add(info, "-fps_mode", "passthrough");
        Add(info, "-c:v", "rawvideo", "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1");
    }

    internal static void Add(ProcessStartInfo info, params string[] arguments)
    {
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
    }

    private void ClearProcess()
    {
        _process?.Dispose();
        _process = null;
        _readerCancellation?.Dispose();
        _readerCancellation = null;
        _readerTask = null;
        _errorTask = null;
        _recording = false;
    }

    public async ValueTask DisposeAsync()
    {
        if (_recording) await StopRecordingAsync();
        else await StopPreviewAsync();
    }
}
