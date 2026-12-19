using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

public sealed record ExportProgress(double Percent, string Status, string Detail, bool IsIndeterminate = false);

public sealed partial class ExportService
{
    private sealed record VideoFramePlan(int First, int Last, long OutputFrames,
        IReadOnlyList<int> DeletedFrames, IReadOnlyList<int> DuplicatedFrames, bool VariableFrameRate);

    public async Task ExportSequenceAsync(
        IReadOnlyList<ProjectClip> clips,
        string outputPath,
        ExportSettings settings,
        WatermarkSettings? watermark,
        IProgress<ExportProgress> progress,
        CancellationToken cancellationToken, double? rangeStart = null, double? rangeDuration = null,
        IReadOnlyList<bool>? mutedAudioTracks = null)
    {
        if (clips.Count == 0) throw new InvalidOperationException("The timeline contains no clips.");
        if (!clips.Any(clip => clip.Media.HasVideoStream))
            throw new InvalidOperationException("The timeline has no video. Add a video clip before exporting.");
        bool Audible(ProjectClip clip) => clip.HasAudio && !(mutedAudioTracks?.ElementAtOrDefault(clip.AudioTrack - 1) ?? false) &&
            !clip.Media.AudioDescription.StartsWith("No audio", StringComparison.OrdinalIgnoreCase);
        var orderedClips = clips.OrderBy(clip => clip.TimelineStart).ToList();
        bool Denoised(ProjectClip clip) => clip.HasVideo &&
            Hqdn3dService.Normalize(Hqdn3dService.Effective(clip.Denoise, clip.NoiseProfile)) != Hqdn3dPreset.Off;
        if (rangeStart is null && orderedClips.Count == 1 && orderedClips[0].TimelineStart <= 0.001 &&
            !(Denoised(orderedClips[0]) && orderedClips[0].SourceOut - orderedClips[0].SourceIn > DenoiseChunkSeconds))
        {
            var clip = orderedClips[0];
            var clipSettings = CloneSettings(settings, clip);
            await ExportAsync(clip.Media, clip.SourceIn, clip.SourceOut, clip.AudioIn, clip.AudioOut,
                outputPath, clipSettings, watermark, progress, cancellationToken, clip.AudioLinked, clip.HasVideo, Audible(clip));
            return;
        }

        // Full exports keep finished pieces until the end, so a failed or canceled export can continue later.
        var resumable = rangeStart is null;
        var tempDirectory = resumable ? ResumeDirectory(outputPath)
            : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outputPath))!, $".videoteka-sequence-{Guid.NewGuid():N}");
        var completed = false;
        var segmentPaths = new List<string>();
        var pieceCount = 0;
        try
        {
            var segments = TimelineComposition.WithoutMutedAudio(rangeStart is null ? TimelineComposition.Build(orderedClips)
                : TimelineComposition.SelectRange(orderedClips, rangeStart.Value, rangeDuration ?? 10), mutedAudioTracks);
            if (segments.Count == 0) throw new InvalidOperationException("There is no timeline content in the selected test range.");
            // Denoise writes a lossless copy of the video before QTGMC (~1 GB a minute for SD FFV1).
            // Long denoised runs go in chunks so that copy never outgrows the output drive.
            var videoRuns = TimelineComposition.SplitLongRuns(TimelineComposition.VideoRuns(segments),
                run => run.Video is { } clip && Denoised(clip) ? DenoiseChunkSeconds : null,
                run => run.Video?.Media.FramesPerSecond ?? 0);
            var timelineHasAudio = orderedClips.Any(Audible);
            var referenceMedia = orderedClips.FirstOrDefault(clip => clip.HasVideo)?.Media ??
                orderedClips.First(clip => clip.Media.HasVideoStream).Media;
            var pieces = videoRuns.Select((segment, index) =>
            {
                var video = segment.Video;
                var media = video?.Media ?? referenceMedia;
                var sourceIn = video is null ? 0 : video.SourceIn + segment.Start - video.TimelineStart;
                var clipSettings = CloneSettings(settings, video ?? orderedClips[0], video);
                if (video is not null) clipSettings.IntroOffset = segment.Start - video.TimelineStart;
                var key = SegmentKey(media, sourceIn, sourceIn + segment.Duration, clipSettings, video is null ? null : watermark, video is not null);
                return (Segment: segment, Video: video, Media: media, SourceIn: sourceIn, Settings: clipSettings,
                    Path: Path.Combine(tempDirectory, $"segment-{index:000}-{key}.mkv"));
            }).ToList();
            pieceCount = pieces.Count;
            if (resumable) PrepareResumeDirectory(tempDirectory, pieces.Select(piece => piece.Path).ToHashSet());
            else Directory.CreateDirectory(tempDirectory);
            CheckFreeSpace(tempDirectory, pieces.Select(piece => (piece.Segment.Duration, File.Exists(piece.Path),
                piece.Video is { } clip && Denoised(clip) ? piece.Media : null, piece.Media.FramesPerSecond)).ToList(), settings);
            var reused = pieces.Count(piece => File.Exists(piece.Path));
            if (reused > 0)
                progress.Report(new ExportProgress(reused * 89d / pieces.Count, "Continuing the previous export",
                    $"{reused} of {pieces.Count} video parts already finished"));
            for (var index = 0; index < videoRuns.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (segment, video, media, sourceIn, clipSettings, segmentPath) = pieces[index];
                segmentPaths.Add(segmentPath);
                if (File.Exists(segmentPath)) continue;
                var partialPath = Path.ChangeExtension(segmentPath, ".partial.mkv");
                var clipIndex = index;
                var clipProgress = new ExportProgressMonitor.Forward(value =>
                {
                    var percent = (clipIndex + value.Percent / 100d) / videoRuns.Count * 89d;
                    progress.Report(value with { Percent = percent, Status = $"Video {clipIndex + 1}/{videoRuns.Count} · {value.Status}" });
                });
                await ExportAsync(media, sourceIn, sourceIn + segment.Duration, sourceIn, sourceIn + segment.Duration,
                    partialPath, clipSettings, video is null ? null : watermark, clipProgress, cancellationToken,
                    includeVideo: video is not null, includeAudio: false);
                File.Move(partialPath, segmentPath);
            }

            var timelineAudio = timelineHasAudio
                ? await PrepareTimelineAudioAsync(segments, tempDirectory, settings,
                    ExportProgressMonitor.Range(progress, 89, 96), cancellationToken) : null;
            progress.Report(new ExportProgress(96, "Joining timeline", $"{orderedClips.Count} clips"));
            var listPath = Path.Combine(tempDirectory, "concat.txt");
            var lines = segmentPaths.Select(path => $"file '{path.Replace("'", "'\\''")}'");
            await File.WriteAllLinesAsync(listPath, lines, cancellationToken);
            var info = NewProcess(ExportToolPaths.Ffmpeg);
            AddArguments(info, "-hide_banner", "-loglevel", "error", "-y", "-f", "concat", "-safe", "0",
                "-i", listPath);
            if (timelineAudio is not null) AddArguments(info, "-i", timelineAudio);
            AddArguments(info, "-map", "0:v:0");
            if (timelineAudio is not null) AddArguments(info, "-map", "1:a:0");
            AddArguments(info, "-c", "copy", outputPath);
            ExportProgressMonitor.EnableFfmpeg(info);
            var joining = new ExportProgressMonitor.Stage(segments.Sum(segment => segment.Duration),
                "Joining timeline", ExportProgressMonitor.Range(progress, 96, 99.5), "s");
            joining.Start();
            using var process = Process.Start(info) ?? throw new InvalidOperationException("FFmpeg concatenation could not be started.");
            using var registration = cancellationToken.Register(() => TryKill(process));
            var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
            var updates = ExportProgressMonitor.ReadFfmpegAsync(process.StandardOutput, joining, cancellationToken, frames: false);
            await Task.WhenAll(process.WaitForExitAsync(cancellationToken), updates);
            if (process.ExitCode != 0) throw new InvalidOperationException($"Timeline concatenation failed: {await errorTask}");
            progress.Report(new ExportProgress(100, "Complete", Path.GetFileName(outputPath)));
            completed = true;
        }
        catch (Exception exception) when (resumable && exception is not OperationCanceledException &&
                                          segmentPaths.Any(File.Exists))
        {
            var resume = new InvalidOperationException(exception.Message +
                $"\nFinished parts are kept ({segmentPaths.Count(File.Exists)} of {pieceCount}): export to the same file again to continue.", exception);
            foreach (System.Collections.DictionaryEntry entry in exception.Data) resume.Data[entry.Key] = entry.Value;
            throw resume;
        }
        finally
        {
            if (completed || !resumable) try { Directory.Delete(tempDirectory, recursive: true); } catch { }
            else foreach (var partial in Directory.Exists(tempDirectory) ? Directory.EnumerateFiles(tempDirectory, "*.partial.mkv").ToList() : [])
                try { File.Delete(partial); } catch { }
        }
    }

    public Task ExportAsync(
        MediaInfo media,
        double inPoint,
        double outPoint,
        string outputPath,
        ExportSettings settings,
        IProgress<ExportProgress> progress,
        CancellationToken cancellationToken) =>
        ExportAsync(media, inPoint, outPoint, inPoint, outPoint, outputPath, settings, null, progress, cancellationToken);

    public async Task ExportAsync(
        MediaInfo media,
        double inPoint,
        double outPoint,
        double audioInPoint,
        double audioOutPoint,
        string outputPath,
        ExportSettings settings,
        WatermarkSettings? watermark,
        IProgress<ExportProgress> progress,
        CancellationToken cancellationToken,
        bool audioLinked = true, bool includeVideo = true, bool includeAudio = true, bool forceAudio = false,
        ProjectClip? audioClip = null, double timelineStart = 0)
    {
        Validate(settings);
        // Lossless RF intermediates can exceed RAM-backed /tmp. Keep them on the output volume.
        var tempDirectory = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outputPath))!, $".videoteka-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDirectory);
        var scriptPath = Path.Combine(tempDirectory, "export.vpy");
        var audioPath = Path.Combine(tempDirectory, "audio.mka");
        var cachePath = Path.Combine(tempDirectory, "source.bsindex");
        var duration = Math.Max(0.04, outPoint - inPoint);

        try
        {
            var renderMedia = media;
            var renderIn = inPoint;
            var renderOut = outPoint;
            var hasDenoise = includeVideo && Hqdn3dService.Normalize(settings.Denoise) != Hqdn3dPreset.Off;
            var denoiseEnd = hasDenoise ? 45d : 0d;
            var renderStart = hasDenoise ? 50d : 2d;
            if (hasDenoise)
            {
                progress.Report(new ExportProgress(0, Hqdn3dService.Name(settings.Denoise), "Preparing lossless video before QTGMC"));
                renderMedia = await Hqdn3dService.PrepareAsync(media, inPoint, duration, settings.Denoise,
                    Path.Combine(tempDirectory, "denoised.mkv"), cancellationToken, settings,
                    ExportProgressMonitor.Range(progress, 0, denoiseEnd), allowDirectSource: true);
                renderIn = 0;
                renderOut = renderMedia.DurationSeconds;
            }
            progress.Report(new ExportProgress(denoiseEnd, "Scanning source timestamps", "Preparing frame plan · stage ETA calculating…", true));
            var framePlan = includeVideo
                ? await BuildVideoFramePlanAsync(renderMedia, renderIn, renderOut, cancellationToken,
                    ExportProgressMonitor.Range(progress, denoiseEnd, denoiseEnd + 1), knownCfr: hasDenoise)
                : new VideoFramePlan(0, 0, Math.Max(1, (long)Math.Round(duration * media.FramesPerSecond)), [], [], false);
            var expectedFrames = framePlan.OutputFrames * settings.FrameRateMultiplier;
            progress.Report(new ExportProgress(denoiseEnd + 1, "Preparing", framePlan.VariableFrameRate
                ? "Conforming variable-frame-rate video to the timeline"
                : "Creating VapourSynth script"));
            await File.WriteAllTextAsync(scriptPath,
                includeVideo ? BuildVapourSynthScript(renderMedia, framePlan, settings, cachePath, inPoint)
                    : BuildBlackVideoScript(media.FramesPerSecond * settings.FrameRateMultiplier, expectedFrames, settings), cancellationToken);

            var audioMedia = audioClip?.Media ?? media;
            var hasAudio = includeAudio && !audioMedia.AudioDescription.StartsWith("No audio", StringComparison.OrdinalIgnoreCase);
            if (hasAudio)
            {
                var audioSourceIn = audioClip is null ? inPoint : audioClip.SourceIn + timelineStart - audioClip.TimelineStart;
                var audioRangeStart = Math.Clamp(AudioTiming.SourcePosition(audioSourceIn, audioClip?.SourceIn ?? audioSourceIn,
                    audioClip?.AudioIn ?? audioInPoint, audioClip?.AudioLinked ?? audioLinked, settings.AudioShiftMilliseconds),
                    AudioTiming.SourceStart(audioClip?.AudioLinked ?? audioLinked, audioClip?.AudioIn ?? audioInPoint),
                    AudioTiming.SourceEnd(audioClip?.AudioLinked ?? audioLinked, audioClip?.AudioOut ?? audioOutPoint, audioMedia.DurationSeconds));
                var processedAudio = await AudioDenoiseService.GetProcessedRangeAsync(audioMedia.Path, audioMedia.DurationSeconds,
                    audioRangeStart, duration, settings.AudioDenoise, cancellationToken,
                    ExportProgressMonitor.Range(progress, denoiseEnd + 1, renderStart - 1));
                progress.Report(new ExportProgress(AudioDenoiseService.IsEnabled(settings.AudioDenoise) ? renderStart - 1 : denoiseEnd + 1, "Preparing audio",
                    $"Shift {settings.AudioShiftMilliseconds:+#;-#;0} ms · gain {settings.AudioGainDb:+0.0;-0.0;0.0} dB"));
                await ExtractAudioAsync(processedAudio.Path,
                    audioClip is null ? inPoint : audioClip.SourceIn + timelineStart - audioClip.TimelineStart,
                    audioClip?.AudioIn ?? audioInPoint, audioClip?.AudioOut ?? audioOutPoint, audioMedia.DurationSeconds,
                    audioClip?.AudioLinked ?? audioLinked, duration, audioPath, settings, cancellationToken,
                    audioClip?.SourceIn, ExportProgressMonitor.Range(progress,
                        AudioDenoiseService.IsEnabled(settings.AudioDenoise) ? renderStart - 1 : denoiseEnd + 1, renderStart - .5), processedAudio.SourceOffset);
            }

            if (!hasAudio && forceAudio)
                await CreateSilentAudioAsync(duration, audioPath, cancellationToken,
                    ExportProgressMonitor.Range(progress, denoiseEnd + 1, renderStart - .5));

            string? watermarkPath = null;
            if (includeVideo && settings.EnableWatermark && watermark is not null && File.Exists(watermark.ImagePath))
            {
                progress.Report(new ExportProgress(renderStart - .5, "Preparing watermark", Path.GetFileName(watermark.ImagePath), true));
                watermarkPath = await PrepareWatermarkAsync(watermark, settings, tempDirectory, cancellationToken);
            }

            progress.Report(new ExportProgress(renderStart, RenderStage(settings), $"Preparing filters → {ExportToolPaths.EncoderLabel(ExportToolPaths.VendorOf(settings.QsvEncPath))} {settings.VideoCodec.ToUpperInvariant()} · stage ETA calculating…", true));
            if (includeVideo && !hasDenoise) new VideoSourceCache().RestoreBestSource(media.Path, cachePath);
            await RunEncoderAsync(media, outputPath, scriptPath, audioPath, hasAudio || forceAudio, watermarkPath, expectedFrames, settings,
                ExportProgressMonitor.Range(progress, renderStart, 99.5), cancellationToken);
            if (includeVideo && !hasDenoise) new VideoSourceCache().StoreBestSource(media.Path, cachePath);
            progress.Report(new ExportProgress(100, "Complete", Path.GetFileName(outputPath)));
        }
        finally
        {
            try { Directory.Delete(tempDirectory, recursive: true); } catch { }
        }
    }

    private static async Task<VideoFramePlan> BuildVideoFramePlanAsync(MediaInfo media, double inPoint,
        double outPoint, CancellationToken cancellationToken, IProgress<ExportProgress>? progress = null, bool knownCfr = false)
    {
        if (knownCfr)
        {
            var count = Math.Max(1, (int)Math.Round(media.DurationSeconds * media.FramesPerSecond));
            var first = Math.Clamp((int)Math.Floor(inPoint * media.FramesPerSecond + 1e-6), 0, count - 1);
            var last = Math.Clamp((int)Math.Ceiling(outPoint * media.FramesPerSecond - 1e-6) - 1, first, count - 1);
            return new VideoFramePlan(first, last, last - first + 1, [], [], false);
        }
        var times = await new VideoSourceCache().TimesAsync(media, progress, cancellationToken);

        var nominalFrames = Math.Max(1, (long)Math.Round(media.DurationSeconds * media.FramesPerSecond));
        var variableFrameRate = Math.Abs(times.Length - nominalFrames) > Math.Max(2, nominalFrames / 100);
        if (!variableFrameRate)
        {
            var first = Math.Clamp((int)Math.Floor(inPoint * media.FramesPerSecond), 0, times.Length - 1);
            var last = Math.Clamp((int)Math.Ceiling(outPoint * media.FramesPerSecond) - 1, first, times.Length - 1);
            return new VideoFramePlan(first, last, last - first + 1, [], [], false);
        }

        var outputFrames = Math.Max(1, (int)Math.Round((outPoint - inPoint) * media.FramesPerSecond));
        var selected = new int[outputFrames];
        for (var i = 0; i < selected.Length; i++)
        {
            var time = inPoint + i / media.FramesPerSecond;
            var index = Array.BinarySearch(times, time);
            if (index < 0) index = ~index - 1;
            else while (index + 1 < times.Length && times[index + 1] <= time) index++;
            selected[i] = Math.Clamp(index, 0, times.Length - 1);
        }
        var selectedFirst = selected[0];
        var selectedLast = selected[^1];
        var deleted = new List<int>();
        var duplicated = new List<int>();
        var sourceIndex = selectedFirst;
        var reducedIndex = 0;
        for (var outputIndex = 0; outputIndex < selected.Length;)
        {
            var wanted = selected[outputIndex];
            while (sourceIndex < wanted) deleted.Add(sourceIndex++ - selectedFirst);
            var repeats = 0;
            while (outputIndex < selected.Length && selected[outputIndex] == wanted)
            {
                repeats++;
                outputIndex++;
            }
            for (var repeat = 1; repeat < repeats; repeat++) duplicated.Add(reducedIndex);
            sourceIndex++;
            reducedIndex++;
        }
        return new VideoFramePlan(selectedFirst, selectedLast, outputFrames, deleted, duplicated, true);
    }

    // sourceStart: source seconds of the first frame, which places the clip's censor boxes.
    private static string BuildVapourSynthScript(MediaInfo media, VideoFramePlan framePlan,
        ExportSettings settings, string cachePath, double sourceStart, bool forStill = false)
    {
        var source = JsonSerializer.Serialize(media.Path);
        var cache = JsonSerializer.Serialize(cachePath);
        var ci = CultureInfo.InvariantCulture;
        // Match the fixed project canvas used by the viewer before applying its global frame.
        var canvasWidth = media.Width;
        var canvasHeight = media.Height;
        if ((long)media.Width * settings.OutputHeight < (long)media.Height * settings.OutputWidth)
            canvasWidth = Math.Max(media.Width, (int)Math.Ceiling(media.Height * (double)settings.OutputWidth / settings.OutputHeight / 2) * 2);
        else if ((long)media.Width * settings.OutputHeight > (long)media.Height * settings.OutputWidth)
            canvasHeight = Math.Max(media.Height, (int)Math.Ceiling(media.Width * (double)settings.OutputHeight / settings.OutputWidth / 2) * 2);
        var borderLeft = EvenFloor((canvasWidth - media.Width) / 2d);
        var borderTop = EvenFloor((canvasHeight - media.Height) / 2d);
        var borderRight = canvasWidth - media.Width - borderLeft;
        var borderBottom = canvasHeight - media.Height - borderTop;
        var pad = borderLeft + borderTop + borderRight + borderBottom > 0
            ? $"clip = core.std.AddBorders(clip, left={borderLeft}, right={borderRight}, top={borderTop}, bottom={borderBottom})"
            : string.Empty;
        var cropLeft = EvenFloor(canvasWidth * settings.CropLeft);
        var cropTop = EvenFloor(canvasHeight * settings.CropTop);
        var cropRight = EvenFloor(canvasWidth * Math.Max(0, 1 - settings.CropLeft - settings.CropWidth));
        var cropBottom = EvenFloor(canvasHeight * Math.Max(0, 1 - settings.CropTop - settings.CropHeight));
        if (canvasWidth - cropLeft - cropRight < 16) cropRight = Math.Max(0, canvasWidth - cropLeft - 16);
        if (canvasHeight - cropTop - cropBottom < 16) cropBottom = Math.Max(0, canvasHeight - cropTop - 16);
        var crop = cropLeft + cropTop + cropRight + cropBottom > 0
            ? $"clip = core.std.CropRel(clip, left={cropLeft}, right={cropRight}, top={cropTop}, bottom={cropBottom})"
            : string.Empty;
        var resize = $"clip = core.resize.Spline36(clip, {settings.OutputWidth}, {settings.OutputHeight})";
        var sharpen = settings.EnableFineSharp
            ? $"clip = finesharp.sharpen(clip, mode=3, sstr={settings.FineSharpStrength.ToString(ci)}, cstr={settings.FineSharpEqualization.ToString(ci)}, xstr=0.0, lstr=1.49, pstr=1.272)"
            : string.Empty;
        var sharpenFirst = settings.FineSharpBeforeUpscale;
        var conform = string.Join("\n", new[]
        {
            framePlan.DeletedFrames.Count > 0
                ? $"clip = core.std.DeleteFrames(clip, frames=[{string.Join(',', framePlan.DeletedFrames)}])"
                : string.Empty,
            framePlan.DuplicatedFrames.Count > 0
                ? $"clip = core.std.DuplicateFrames(clip, frames=[{string.Join(',', framePlan.DuplicatedFrames)}])"
                : string.Empty
        }.Where(line => line.Length > 0));
        var fpsNumerator = Math.Max(1, (int)Math.Round(media.FramesPerSecond * 1_000_000));

        var deinterlace = settings.EnableDeinterlace ? $$"""
            clip = core.std.SetFieldBased(clip, {{(Hqdn3dService.BottomFirst(media.FieldOrder) ? 1 : 2)}})
            clip = core.scd.Detect(clip)
            clip = havsfunc.QTGMC(clip, TFF={{(Hqdn3dService.BottomFirst(media.FieldOrder) ? "False" : "True")}}, Preset={{JsonSerializer.Serialize(settings.QtgmcPreset)}}, InputType=0, SourceMatch={{settings.SourceMatch}}, Sharpness={{settings.QtgmcSharpness.ToString(ci)}})
            """ : "clip = core.std.SetFieldBased(clip, 0)";
        return $$"""
            import vapoursynth as vs
            {{(settings.EnableDeinterlace ? "import havsfunc" : "")}}
            import finesharp

            core = vs.core
            {{QtgmcGpuService.Script(settings)}}
            clip = core.bs.VideoSource(source={{source}}, track=0, cachemode=2, cachepath={{cache}})
            clip = core.std.Trim(clip, first={{framePlan.First}}, last={{framePlan.Last}})
            {{conform}}
            clip = core.std.AssumeFPS(clip, fpsnum={{fpsNumerator}}, fpsden=1000000)
            {{deinterlace}}
            {{Censors.VapourSynthFilter(settings.Censors, sourceStart, media.FramesPerSecond * settings.FrameRateMultiplier, media.Width, media.Height)}}
            {{pad}}
            {{crop}}
            {{(sharpenFirst ? sharpen : string.Empty)}}
            {{resize}}
            {{(!sharpenFirst ? sharpen : string.Empty)}}
            {{VideoColorAdjustment.VapourSynthFilter(settings.Brightness, settings.Contrast, media.Height > 576, settings.Saturation)}}
            # Still images retain full chroma/precision until conversion to PNG.
            clip = core.resize.Spline36(clip, format={{(forStill ? "vs.YUV444P16" : "vs.YUV420P8")}}, dither_type="error_diffusion")
            {{(forStill ? string.Empty : IntroEffects.VapourSynthFilter(settings.Intro, settings.IntroDuration, settings.IntroOffset, media.FramesPerSecond * settings.FrameRateMultiplier))}}
            clip.set_output()
            """;
    }

    internal async Task RenderStillAsync(MediaInfo media, double position, ExportSettings settings, string outputPath,
        CancellationToken token, IProgress<ExportProgress>? progress = null)
    {
        var directory = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outputPath))!, ".still-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var fps = Math.Max(1, media.FramesPerSecond);
            var total = Math.Max(1, (long)Math.Ceiling(media.DurationSeconds * fps - 1e-6));
            var frame = Math.Clamp((long)Math.Floor(position * fps + 1e-6), 0, total - 1);
            var first = Math.Max(0, frame - 8); var last = Math.Min(total - 1, frame + 8);
            // Real neighbours preserve temporal denoising and QTGMC context for the selected still.
            var prepared = await Hqdn3dService.PrepareAsync(media, first / fps, (last - first + 1) / fps,
                settings.Denoise, Path.Combine(directory, "source.mkv"), token, settings,
                ExportProgressMonitor.Range(progress, 0, 45));
            var plan = await BuildVideoFramePlanAsync(prepared, 0, prepared.DurationSeconds, token, knownCfr: true);
            var script = Path.Combine(directory, "still.vpy");
            await File.WriteAllTextAsync(script, BuildVapourSynthScript(prepared, plan, settings,
                Path.Combine(directory, "source.bsindex"), first / fps, forStill: true), token);
            var selected = Math.Clamp((frame - first) * settings.FrameRateMultiplier, 0, plan.OutputFrames * settings.FrameRateMultiplier - 1).ToString(CultureInfo.InvariantCulture);
            var vsInfo = NewProcess(settings.VspipePath); vsInfo.RedirectStandardOutput = true;
            vsInfo.Environment["VAPOURSYNTH_EXTRA_PLUGIN_PATH"] = settings.ExtraPluginPath;
            vsInfo.Environment["PYTHONPATH"] = settings.PythonModulePath;
            AddArguments(vsInfo, "--progress", "--start", selected, "--end", selected, "-c", "y4m", script, "-");
            var encodeInfo = NewProcess(ExportToolPaths.Ffmpeg); encodeInfo.RedirectStandardInput = true;
            AddArguments(encodeInfo, "-v", "error", "-y", "-i", "pipe:0", "-frames:v", "1", "-vf",
                "scale=in_color_matrix=" + (media.Height > 576 ? "bt709" : "bt601") + ",format=rgb24",
                "-c:v", "png", outputPath);
            progress?.Report(new ExportProgress(45, "Rendering processed screenshot", (settings.EnableDeinterlace ? "QTGMC · " : "") + "crop · resize · FineSharp · color", true));
            using var vs = Process.Start(vsInfo) ?? throw new InvalidOperationException("Could not start still-image filtering.");
            Process encoder;
            try { encoder = Process.Start(encodeInfo) ?? throw new InvalidOperationException("Could not start PNG encoder."); }
            catch { TryKill(vs); throw; }
            using var encoderLifetime = encoder;
            using var stop = token.Register(() => { TryKill(vs); TryKill(encoder); });
            var vsErrors = vs.StandardError.ReadToEndAsync(); var encodeErrors = encoder.StandardError.ReadToEndAsync();
            try
            {
                await vs.StandardOutput.BaseStream.CopyToAsync(encoder.StandardInput.BaseStream, token);
                encoder.StandardInput.Close();
                await Task.WhenAll(vs.WaitForExitAsync(token), encoder.WaitForExitAsync(token));
                if (vs.ExitCode != 0 || encoder.ExitCode != 0)
                    throw ExportDiagnostics.RenderFailure(await vsErrors, await encodeErrors, null);
            }
            finally { TryKill(vs); TryKill(encoder); }
            progress?.Report(new ExportProgress(100, "Screenshot ready", Path.GetFileName(media.Path)));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    internal static string BuildBlackVideoScript(double fps, long frameCount, ExportSettings settings) => $$"""
        import vapoursynth as vs
        core = vs.core
        clip = core.std.BlankClip(width={{settings.OutputWidth}}, height={{settings.OutputHeight}},
            format=vs.YUV420P8, length={{frameCount}}, fpsnum={{Math.Max(1, (int)Math.Round(fps * 1_000_000))}},
            fpsden=1000000, color=[16, 128, 128])
        clip.set_output()
        """;

    private static async Task CreateSilentAudioAsync(double duration, string audioPath, CancellationToken token,
        IProgress<ExportProgress>? progress = null, bool lossless = false)
    {
        var info = NewProcess(ExportToolPaths.Ffmpeg);
        AddArguments(info, "-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i",
            "anullsrc=channel_layout=stereo:sample_rate=48000", "-t", Format(duration),
            "-c:a", lossless ? "pcm_s16le" : "aac", "-b:a", "192k", audioPath);
        ExportProgressMonitor.EnableFfmpeg(info);
        var stage = new ExportProgressMonitor.Stage(duration, "Preparing silent audio", progress, "s");
        stage.Start();
        using var process = Process.Start(info) ?? throw new InvalidOperationException("FFmpeg silence generator could not be started.");
        using var registration = token.Register(() => TryKill(process));
        var errorTask = process.StandardError.ReadToEndAsync(token);
        var updates = ExportProgressMonitor.ReadFfmpegAsync(process.StandardOutput, stage, token, frames: false);
        await Task.WhenAll(process.WaitForExitAsync(token), updates);
        if (process.ExitCode != 0) throw new InvalidOperationException($"Silent audio preparation failed: {await errorTask}");
    }

    private static async Task ExtractAudioAsync(string sourcePath, double videoIn, double audioIn, double audioOut,
        double mediaDuration, bool linked, double videoDuration, string audioPath, ExportSettings settings,
        CancellationToken cancellationToken, double? videoSourceIn = null, IProgress<ExportProgress>? progress = null, double sourceOffset = 0, bool lossless = false)
    {
        var sourcePosition = AudioTiming.SourcePosition(videoIn, videoSourceIn ?? videoIn, audioIn, linked,
            settings.AudioShiftMilliseconds);
        var sourceMinimum = AudioTiming.SourceStart(linked, audioIn);
        var sourceMaximum = AudioTiming.SourceEnd(linked, audioOut, mediaDuration);
        var sourceStart = Math.Clamp(sourcePosition, sourceMinimum, sourceMaximum);
        var delayMilliseconds = sourcePosition < sourceMinimum
            ? (int)Math.Round((sourceMinimum - sourcePosition) * 1000) : 0;
        var sourceDuration = Math.Max(0.04, Math.Min(sourceMaximum - sourceStart,
            videoDuration - delayMilliseconds / 1000d));
        var gain = settings.AudioGainDb.ToString("0.###", CultureInfo.InvariantCulture);
        var filter = $"atrim=duration={Format(sourceDuration)},asetpts=PTS-STARTPTS,volume={gain}dB," +
                     $"adelay={delayMilliseconds}:all=1,apad,atrim=duration={Format(videoDuration)}";
        var info = NewProcess(ExportToolPaths.Ffmpeg);
        AddArguments(info, "-hide_banner", "-loglevel", "error", "-y", "-ss", Format(Math.Max(0, sourceStart - sourceOffset)), "-i", sourcePath,
            "-t", Format(videoDuration), "-vn", "-map", "0:a:0?", "-af", filter,
            "-ar", "48000", "-ac", "2", "-c:a", lossless ? "pcm_s16le" : "aac", "-b:a", "192k", "-avoid_negative_ts", "make_zero", audioPath);
        ExportProgressMonitor.EnableFfmpeg(info);
        var stage = new ExportProgressMonitor.Stage(videoDuration, "Preparing audio", progress, "s");
        stage.Start();
        using var process = Process.Start(info) ?? throw new InvalidOperationException("FFmpeg could not be started.");
        using var registration = cancellationToken.Register(() => TryKill(process));
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        var updates = ExportProgressMonitor.ReadFfmpegAsync(process.StandardOutput, stage, cancellationToken, frames: false);
        await Task.WhenAll(process.WaitForExitAsync(cancellationToken), updates);
        if (process.ExitCode != 0) throw new InvalidOperationException($"Audio preparation failed: {await errorTask}");
    }

    private static async Task<string> PrepareWatermarkAsync(WatermarkSettings watermark, ExportSettings settings,
        string tempDirectory, CancellationToken cancellationToken)
    {
        var outputPath = Path.Combine(tempDirectory, "watermark.png");
        var ci = CultureInfo.InvariantCulture;
        var scaledWidth = Math.Max(2, (int)Math.Round(settings.OutputWidth * watermark.Width));
        var centerX = (watermark.CenterX * settings.OutputWidth).ToString("0.###", ci);
        var centerY = (watermark.CenterY * settings.OutputHeight).ToString("0.###", ci);
        var angle = (watermark.RotationDegrees * Math.PI / 180).ToString("0.########", ci);
        var filter = $"[0:v]scale={scaledWidth}:-1:flags=lanczos,format=rgba," +
                     $"rotate={angle}:ow=rotw({angle}):oh=roth({angle}):c=none[wm];" +
                     $"color=c=black@0.0:s={settings.OutputWidth}x{settings.OutputHeight},format=rgba[canvas];" +
                     $"[canvas][wm]overlay=x={centerX}-overlay_w/2:y={centerY}-overlay_h/2:format=auto";
        var info = NewProcess(ExportToolPaths.Ffmpeg);
        AddArguments(info, "-hide_banner", "-loglevel", "error", "-y", "-i", watermark.ImagePath,
            "-filter_complex", filter, "-frames:v", "1", outputPath);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("FFmpeg watermark preparation could not be started.");
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode != 0) throw new InvalidOperationException($"Watermark preparation failed: {await errorTask}");
        return outputPath;
    }

    private static async Task RunEncoderAsync(
        MediaInfo media,
        string outputPath,
        string scriptPath,
        string audioPath,
        bool hasAudio,
        string? watermarkPath,
        long expectedFrames,
        ExportSettings settings,
        IProgress<ExportProgress> progress,
        CancellationToken cancellationToken)
    {
        var outputFps = media.FramesPerSecond * settings.FrameRateMultiplier;
        var qsvInfo = NewProcess(settings.QsvEncPath);
        var vendor = ExportToolPaths.VendorOf(settings.QsvEncPath);
        // Only the Linux build of QSVEncC has --backend qsv; the Windows build stops with "Unknown option",
        // and VCEEncC's Linux --backend takes amf/vaapi (its default, auto, is right).
        if (!OperatingSystem.IsWindows() && vendor == EncoderVendor.Intel) AddArguments(qsvInfo, "--backend", "qsv");
        // vspipe writes planar 8-bit 4:2:0: QSVEncC calls it yuv420p, NVEncC and VCEEncC only know it as yv12.
        AddArguments(qsvInfo,
            "--raw", "--input-res", $"{settings.OutputWidth}x{settings.OutputHeight}",
            "--fps", Format(outputFps), "--input-csp", vendor == EncoderVendor.Intel ? "yuv420p" : "yv12", "-i", "-");
        AddVideoEncoderOptions(qsvInfo, settings);
        if (!string.IsNullOrWhiteSpace(watermarkPath))
            AddArguments(qsvInfo, "--vpp-overlay", $"file={watermarkPath},pos=0x0");
        if (hasAudio) AddArguments(qsvInfo, "--audio-source", audioPath, "--audio-copy");
        AddArguments(qsvInfo, "-o", outputPath);
        qsvInfo.RedirectStandardInput = true;

        var vspipeInfo = NewProcess(settings.VspipePath);
        AddArguments(vspipeInfo, "--progress", scriptPath, "-");
        vspipeInfo.RedirectStandardOutput = true;
        if (!string.IsNullOrWhiteSpace(settings.ExtraPluginPath))
            vspipeInfo.Environment["VAPOURSYNTH_EXTRA_PLUGIN_PATH"] = settings.ExtraPluginPath;
        if (!string.IsNullOrWhiteSpace(settings.PythonModulePath))
            vspipeInfo.Environment["PYTHONPATH"] = settings.PythonModulePath;

        using var qsv = Process.Start(qsvInfo) ?? throw new InvalidOperationException($"{ExportToolPaths.EncoderName(vendor)} could not be started.");
        using var vspipe = Process.Start(vspipeInfo) ?? throw new InvalidOperationException("vspipe could not be started.");
        using var registration = cancellationToken.Register(() =>
        {
            TryKill(vspipe);
            TryKill(qsv);
        });

        var qsvErrorTask = qsv.StandardError.ReadToEndAsync(cancellationToken);
        var vsErrorTask = ExportProgressMonitor.ReadVapourSynthAsync(vspipe.StandardError, expectedFrames,
            RenderStage(settings), progress, cancellationToken);
        Exception? pipeFailure = null;
        try
        {
            await vspipe.StandardOutput.BaseStream.CopyToAsync(qsv.StandardInput.BaseStream, cancellationToken);
            qsv.StandardInput.Close();
        }
        catch (IOException exception)
        {
            pipeFailure = exception;
            TryKill(vspipe);
        }
        await Task.WhenAll(vspipe.WaitForExitAsync(cancellationToken), vsErrorTask);
        progress.Report(new ExportProgress(99.9, "Finalizing encode", "Writing final packets and video container", true));
        await Task.WhenAll(qsv.WaitForExitAsync(cancellationToken), qsvErrorTask);

        if (vspipe.ExitCode != 0 || qsv.ExitCode != 0)
        {
            var vsError = await vsErrorTask;
            throw ExportDiagnostics.RenderFailure(vsError, await qsvErrorTask, pipeFailure, ExportToolPaths.EncoderName(vendor));
        }
    }

    private static ProcessStartInfo NewProcess(string executable) => new(executable)
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardError = true
    };

    private static void AddArguments(ProcessStartInfo info, params string[] arguments)
    {
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
    }

    private static string RenderStage(ExportSettings settings) =>
        (settings.EnableDeinterlace ? "QTGMC + render" : "Render") +
        (settings.EnableDeinterlace && settings.EnableQtgmcGpu ? " · Vulkan NNEDI3" : string.Empty);

    private static void AddVideoEncoderOptions(ProcessStartInfo info, ExportSettings settings)
    {
        var vendor = ExportToolPaths.VendorOf(settings.QsvEncPath);
        AddArguments(info, "-c", settings.VideoCodec.ToLowerInvariant(), "--profile", "main",
            vendor == EncoderVendor.Intel ? "--quality" : "--preset", EncoderPreset(vendor, settings.EncoderQuality), "--cqp", settings.EffectiveCqpQuality.ToString(CultureInfo.InvariantCulture),
            "--output-depth", "8");
    }

    // QSVEncC's --quality names (best … fastest) as NVEncC's P7 … P1 and VCEEncC's slower … fast presets.
    internal static string EncoderPreset(EncoderVendor vendor, string quality) => vendor switch
    {
        EncoderVendor.Nvidia => quality switch
        {
            "best" or "higher" => "P7", "high" => "P6", "balanced" => "P4", "fast" => "P3", "faster" => "P2", _ => "P1"
        },
        EncoderVendor.Amd => quality switch
        {
            "best" or "higher" => "slower", "high" => "slow", "balanced" => "balanced", _ => "fast"
        },
        _ => quality
    };

    private static string Format(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
    private static int EvenFloor(double value) => Math.Max(0, (int)Math.Floor(value / 2) * 2);

    private static void Validate(ExportSettings settings)
    {
        if (!File.Exists(settings.VspipePath)) throw new FileNotFoundException("vspipe was not found.", settings.VspipePath);
        if (!File.Exists(settings.QsvEncPath))
            throw new FileNotFoundException($"{ExportToolPaths.EncoderName(ExportToolPaths.VendorOf(settings.QsvEncPath))} was not found.", settings.QsvEncPath);
        if (!Directory.Exists(settings.ExtraPluginPath))
            throw new DirectoryNotFoundException($"VapourSynth plugin directory was not found: {settings.ExtraPluginPath}");
        if (!Directory.Exists(settings.PythonModulePath))
            throw new DirectoryNotFoundException($"VapourSynth Python modules were not found: {settings.PythonModulePath}");
        if (settings.OutputWidth < 16 || settings.OutputHeight < 16) throw new ArgumentOutOfRangeException(nameof(settings), "Invalid output resolution.");
        if (settings.VideoCodec is not ("hevc" or "av1"))
            throw new ArgumentOutOfRangeException(nameof(settings), "Video codec must be HEVC or AV1.");
        var maxQp = settings.VideoCodec == "av1" ? 255 : 51;
        if (settings.EffectiveCqpQuality < 0 || settings.EffectiveCqpQuality > maxQp)
            throw new ArgumentOutOfRangeException(nameof(settings), $"CQP quality must be 0–{maxQp} for {settings.VideoCodec.ToUpperInvariant()}.");
    }

    private static void TryKill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
    }

    internal static double DenoiseChunkSeconds { get; set; } = 600;

    private static ExportSettings CloneSettings(ExportSettings source, ProjectClip clip, ProjectClip? video = null) => new()
    {
        EnableDeinterlace = source.EnableDeinterlace,
        EnableWatermark = source.EnableWatermark,
        QtgmcPreset = source.QtgmcPreset,
        SourceMatch = source.SourceMatch,
        QtgmcSharpness = source.QtgmcSharpness,
        EnableQtgmcGpu = source.EnableQtgmcGpu,
        QtgmcGpuDeviceIndex = source.QtgmcGpuDeviceIndex,
        GpuName = source.GpuName,
        OutputWidth = source.OutputWidth,
        OutputHeight = source.OutputHeight,
        EnableFineSharp = source.EnableFineSharp,
        FineSharpStrength = source.FineSharpStrength,
        FineSharpEqualization = source.FineSharpEqualization,
        FineSharpBeforeUpscale = source.FineSharpBeforeUpscale,
        VideoCodec = source.VideoCodec,
        CqpQuality = source.EffectiveCqpQuality,
        AudioShiftMilliseconds = clip.AudioShiftMilliseconds,
        Denoise = Hqdn3dService.Effective((video ?? clip).Denoise, (video ?? clip).NoiseProfile),
        NoiseProfile = (video ?? clip).NoiseProfile,
        Brightness = (video ?? clip).Brightness,
        Contrast = (video ?? clip).Contrast,
        Saturation = (video ?? clip).Saturation,
        Intro = (video ?? clip).Intro,
        IntroDuration = (video ?? clip).IntroDuration,
        Censors = (video ?? clip).Censors.Count > 0 ? Censors.Clone((video ?? clip).Censors) : null,
        AudioGainDb = clip.AudioGainDb,
        AudioDenoise = clip.AudioDenoise,
        CropLeft = source.CropLeft,
        CropTop = source.CropTop,
        CropWidth = source.CropWidth,
        CropHeight = source.CropHeight,
        EncoderQuality = source.EncoderQuality,
        VspipePath = source.VspipePath,
        QsvEncPath = source.QsvEncPath,
        ExtraPluginPath = source.ExtraPluginPath,
        PythonModulePath = source.PythonModulePath
    };
}
