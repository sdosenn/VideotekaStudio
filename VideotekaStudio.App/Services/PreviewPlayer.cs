using System.Diagnostics;
using System.Globalization;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

public sealed class PreviewFrameEventArgs(byte[] pixels, int width, int height, double positionSeconds,
    int generation, string sourcePath, bool isStillFrame = false) : EventArgs
{
    public byte[] Pixels { get; } = pixels;
    public int Width { get; } = width;
    public int Height { get; } = height;
    public double PositionSeconds { get; } = positionSeconds;
    public int Generation { get; } = generation;
    public string SourcePath { get; } = sourcePath;
    public bool IsStillFrame { get; } = isStillFrame;
}

// One audio track to hear during playback: Start and SourceDuration are source seconds, delay pads its start.
public sealed record PreviewAudio(string Path, double Start, double SourceDuration, int DelayMilliseconds,
    double GainDb, AudioDenoiseSettings? Denoise);

public sealed class PlaybackFinishedEventArgs(bool completedNormally, int generation) : EventArgs
{
    public bool CompletedNormally { get; } = completedNormally;
    public int Generation { get; } = generation;
}

public sealed class PreviewPlayer : IDisposable
{
    public const int MaxPreviewWidth = 960;
    public const int MaxPreviewHeight = 540;
    private const int PulseBufferMilliseconds = 300;

    public static (int Width, int Height) PreviewSize(int sourceWidth, int sourceHeight)
    {
        var scale = Math.Min(MaxPreviewWidth / (double)Math.Max(1, sourceWidth),
            MaxPreviewHeight / (double)Math.Max(1, sourceHeight));
        return (Math.Max(2, (int)Math.Floor(sourceWidth * scale / 2) * 2),
            Math.Max(2, (int)Math.Floor(sourceHeight * scale / 2) * 2));
    }

    private CancellationTokenSource? _playbackCancellation;
    private Process? _process;
    private Process[] _audioProcesses = [];
    private int _generation;
    public int Generation => Volatile.Read(ref _generation);

    public event EventHandler<PreviewFrameEventArgs>? FrameReady;
    public event EventHandler<PlaybackFinishedEventArgs>? PlaybackFinished;

    public bool IsPlaying => _playbackCancellation is not null;
    public event Action<ExportProgress>? AudioPreparationProgress;

    public async Task ShowFrameAsync(string path, double positionSeconds, int sourceWidth, int sourceHeight,
        CancellationToken cancellationToken = default, bool quickPreview = false, bool hasVideo = true,
        Hqdn3dPreset denoise = Hqdn3dPreset.Off, string fieldOrder = "progressive", string? noiseProfile = null)
    {
        if (!hasVideo || !Hqdn3dService.NeedsPreparation(denoise) || quickPreview ||
            denoise == Hqdn3dPreset.NoiseProfile && !NoiseProfileService.HasProfile(noiseProfile))
        {
            await ShowFrameCoreAsync(path, positionSeconds, sourceWidth, sourceHeight, cancellationToken,
                quickPreview, hasVideo, Hqdn3dService.PlaybackProxy(denoise), fieldOrder);
            return;
        }
        if (IsPlaying) Stop();
        var generation = Generation;
        var directory = Path.Combine(Path.GetTempPath(), $"videoteka-motion-preview-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var media = await new FfprobeService().ProbeAsync(path, cancellationToken);
            await Hqdn3dService.PrepareAsync(media with { FieldOrder = fieldOrder }, positionSeconds,
                1 / Math.Max(1, media.FramesPerSecond), denoise, Path.Combine(directory, "preview.mkv"), cancellationToken,
                new ExportSettings { NoiseProfile = noiseProfile });
            cancellationToken.ThrowIfCancellationRequested();
            if (generation != Generation) return;
            await ShowFrameCoreAsync(Path.Combine(directory, "preview.mkv"), 0, sourceWidth, sourceHeight,
                cancellationToken, frameSourcePath: path, framePosition: positionSeconds);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private async Task ShowFrameCoreAsync(string path, double positionSeconds, int sourceWidth, int sourceHeight,
        CancellationToken cancellationToken = default, bool quickPreview = false, bool hasVideo = true,
        Hqdn3dPreset denoise = Hqdn3dPreset.Off, string fieldOrder = "progressive",
        string? frameSourcePath = null, double? framePosition = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (IsPlaying) Stop();
        var generation = Generation;
        var (width, height) = PreviewSize(sourceWidth, sourceHeight);
        if (quickPreview)
        {
            width = Math.Max(2, width / 4 * 2);
            height = Math.Max(2, height / 4 * 2);
        }
        if (!hasVideo)
        {
            FrameReady?.Invoke(this, new PreviewFrameEventArgs(new byte[width * height * 4], width, height,
                positionSeconds, generation, path, isStillFrame: true));
            return;
        }
        using var process = StartFfmpeg(path, positionSeconds, singleFrame: true, width, height, denoise, fieldOrder);
        var errorTask = process.StandardError.ReadToEndAsync();
        using var registration = cancellationToken.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
        });
        try
        {
            var frame = new byte[width * height * 4];
            if (await ReadExactlyAsync(process.StandardOutput.BaseStream, frame, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (generation == Generation)
                    FrameReady?.Invoke(this, new PreviewFrameEventArgs(frame, width, height, framePosition ?? positionSeconds,
                        generation, frameSourcePath ?? path, isStillFrame: true));
            }
            await process.WaitForExitAsync(cancellationToken);
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"FFmpeg preview failed: {(await errorTask).Trim()}");
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
        }
    }

    // Each audio track gets its own pulse stream; the sound server mixes them.
    public Task PlayAsync(string path, double startSeconds, double endSeconds, double fps,
        int sourceWidth, int sourceHeight, IReadOnlyList<PreviewAudio> audio,
        bool hasVideo = true, Hqdn3dPreset denoise = Hqdn3dPreset.Off, string fieldOrder = "progressive")
    {
        Stop();
        var generation = Generation;
        var playbackCancellation = new CancellationTokenSource();
        var (width, height) = PreviewSize(sourceWidth, sourceHeight);
        var process = hasVideo ? StartFfmpeg(path, startSeconds, singleFrame: false, width, height, Hqdn3dService.PlaybackProxy(denoise), fieldOrder) : null;
        var audioProcesses = audio.Select(track => TryStartAudio(track.Path, track.Start, endSeconds - startSeconds,
                track.SourceDuration, track.DelayMilliseconds, track.GainDb, track.Denoise, playbackCancellation.Token,
                error => AudioPreparationProgress?.Invoke(new ExportProgress(0, "Audio preview error", error))))
            .OfType<Process>().ToArray();
        _playbackCancellation = playbackCancellation;
        _process = process;
        _audioProcesses = audioProcesses;
        var token = playbackCancellation.Token;
        return Task.Run(async () =>
        {
            var frameDuration = TimeSpan.FromSeconds(1.0 / Math.Max(1, fps));
            var stopwatch = Stopwatch.StartNew();
            var frameIndex = 0L;
            var completedNormally = false;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    var position = startSeconds + frameIndex / fps;
                    if (position >= endSeconds) break;
                    var frame = new byte[width * height * 4];
                    if (process is not null && !await ReadExactlyAsync(process.StandardOutput.BaseStream, frame, token)) break;
                    if (token.IsCancellationRequested || generation != Generation) break;
                    FrameReady?.Invoke(this, new PreviewFrameEventArgs(frame, width, height, position, generation, path));
                    frameIndex++;
                    var target = TimeSpan.FromTicks(frameDuration.Ticks * frameIndex);
                    var delay = target - stopwatch.Elapsed;
                    if (delay > TimeSpan.Zero) await Task.Delay(delay, token);
                }
                completedNormally = !token.IsCancellationRequested;
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                playbackCancellation.Cancel();
                TryStopProcess(process);
                foreach (var audioProcess in audioProcesses) TryStopProcess(audioProcess);
                playbackCancellation.Dispose();
                if (ReferenceEquals(_playbackCancellation, playbackCancellation))
                {
                    _playbackCancellation = null;
                    if (ReferenceEquals(_process, process)) _process = null;
                    if (ReferenceEquals(_audioProcesses, audioProcesses)) _audioProcesses = [];
                    PlaybackFinished?.Invoke(this, new PlaybackFinishedEventArgs(completedNormally, generation));
                }
            }
        }, token);
    }

    public void Stop()
    {
        Interlocked.Increment(ref _generation);
        _playbackCancellation?.Cancel();
        _playbackCancellation = null;
        StopProcess();
    }

    private static Process StartFfmpeg(string path, double positionSeconds, bool singleFrame, int width, int height,
        Hqdn3dPreset denoise, string fieldOrder)
    {
        var info = new ProcessStartInfo(ExportToolPaths.Ffmpeg)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        var enabled = Hqdn3dService.Normalize(denoise) != Hqdn3dPreset.Off;
        var seek = enabled ? Math.Max(0, positionSeconds - .5) : positionSeconds;
        var filter = enabled
            ? Hqdn3dService.Filter(denoise, fieldOrder) + $",trim=start={Hqdn3dService.Format(positionSeconds - seek)},setpts=PTS-STARTPTS,"
            : string.Empty;
        foreach (var argument in new[]
        {
            "-hide_banner", "-loglevel", "error", "-ss", Hqdn3dService.Format(seek),
            "-i", path, "-map", "0:v:0", "-an", "-vf",
            filter + $"scale={width}:{height}",
            "-pix_fmt", "bgra", "-f", "rawvideo"
        }) info.ArgumentList.Add(argument);
        if (singleFrame)
        {
            info.ArgumentList.Add("-frames:v");
            info.ArgumentList.Add("1");
        }
        info.ArgumentList.Add("pipe:1");
        return Process.Start(info) ?? throw new InvalidOperationException("FFmpeg preview could not be started.");
    }

    private static Process? TryStartAudio(string path, double positionSeconds, double playbackDurationSeconds,
        double sourceDurationSeconds, int delayMilliseconds, double gainDb,
        AudioDenoiseSettings? denoise, CancellationToken token, Action<string> failed)
    {
        try
        {
            var info = new ProcessStartInfo(ExportToolPaths.Ffmpeg)
            {
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            var playbackDuration = Math.Max(0.04, playbackDurationSeconds);
            var sourceDuration = Math.Max(0.04, Math.Min(sourceDurationSeconds,
                playbackDuration - Math.Max(0, delayMilliseconds) / 1000d));
            var filter = $"atrim=duration={sourceDuration.ToString("0.###", CultureInfo.InvariantCulture)}," +
                $"asetpts=PTS-STARTPTS,volume={gainDb.ToString("0.###", CultureInfo.InvariantCulture)}dB," +
                $"adelay={Math.Max(0, delayMilliseconds)}:all=1,apad," +
                $"atrim=duration={(playbackDuration + PulseBufferMilliseconds / 1000d).ToString("0.###", CultureInfo.InvariantCulture)}";
            var streaming = AudioDenoiseService.StreamsInPreview(denoise);
            // UVR plays its cleaned file, which keeps the source timing; until it is ready the source plays.
            if (AudioDenoiseService.IsEnabled(denoise) && !streaming && UvrDenoiseService.CachedPath(path) is { } cleaned)
                path = cleaned;
            info.RedirectStandardInput = streaming;
            // No -re: it stalls about a second after seeking in captured FLAC/MKV files. The blocking pulse
            // output paces playback instead; the extra padding outlives its buffer and the player kills it on time.
            foreach (var argument in new[] { "-nostdin", "-hide_banner", "-loglevel", "error" }) info.ArgumentList.Add(argument);
            var inputArguments = streaming
                ? new[] { "-probesize", "32", "-analyzeduration", "0", "-f", "f32le", "-ar", "48000", "-ac", "2", "-i", "pipe:0" }
                : new[] { "-ss", positionSeconds.ToString("0.###", CultureInfo.InvariantCulture), "-i", path };
            foreach (var argument in inputArguments) info.ArgumentList.Add(argument);
            foreach (var argument in new[]
            {
                "-map", "0:a:0", "-vn", "-af", filter,
                "-c:a", "pcm_s16le", "-f", "pulse",
                "-buffer_duration", PulseBufferMilliseconds.ToString(CultureInfo.InvariantCulture), "default"
            }) info.ArgumentList.Add(argument);
            var process = Process.Start(info);
            if (process is not null)
            {
                _ = process.StandardError.ReadToEndAsync();
                if (streaming) _ = Task.Run(async () =>
                {
                    using var stop = token.Register(() => { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { } });
                    try
                    {
                        await AudioDenoiseService.ProcessPreviewAsync(path, positionSeconds, sourceDuration,
                            denoise!, process.StandardInput.BaseStream, token);
                    }
                    catch (Exception error) { if (!token.IsCancellationRequested) failed(error.Message); }
                    finally { try { process.StandardInput.Close(); } catch { } }
                });
            }
            return process;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<bool> ReadExactlyAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset), cancellationToken);
            if (read == 0) return false;
            offset += read;
        }
        return true;
    }

    private void StopProcess()
    {
        TryStopProcess(_process);
        foreach (var audioProcess in _audioProcesses) TryStopProcess(audioProcess);
        _process = null;
        _audioProcesses = [];
    }

    private static void TryStopProcess(Process? process)
    {
        if (process is null) return;
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch
        {
        }
        process.Dispose();
    }

    public void Dispose()
    {
        Stop();
        _playbackCancellation?.Dispose();
    }
}
