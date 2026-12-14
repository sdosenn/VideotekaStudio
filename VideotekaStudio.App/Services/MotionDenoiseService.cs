using System.Diagnostics;
using System.Text.Json;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

/// <summary>Field-safe, full precision motion-compensated temporal filtering before QTGMC.</summary>
public static class MotionDenoiseService
{
    internal static async Task<MediaInfo> PrepareAsync(MediaInfo media, double start, double duration,
        Hqdn3dPreset preset, string outputPath, CancellationToken token, ExportSettings? tools = null,
        IProgress<ExportProgress>? progress = null, bool allowDirectSource = false)
    {
        token.ThrowIfCancellationRequested();
        var directory = Path.Combine(Path.GetDirectoryName(outputPath)!, $"motion-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            // Exports may reuse an indexed CFR FFV1 master directly. Preview/still
            // requests keep bounded decoding to avoid indexing a huge master on first seek.
            // Keep real neighbours on both sides; trim only after filtering.
            var fps = Math.Max(1, media.FramesPerSecond);
            var first = Math.Max(0, (long)Math.Floor(start * fps + 1e-6));
            var seekFrame = Math.Max(0, first - 3);
            var warmup = first - seekFrame;
            var count = Math.Max(1, (long)Math.Ceiling(duration * fps - 1e-6));
            var sourceCache = new VideoSourceCache();
            var direct = false;
            if (allowDirectSource && media.VideoCodec.Equals("ffv1", StringComparison.OrdinalIgnoreCase))
            {
                var times = await sourceCache.TimesAsync(media,
                    ExportProgressMonitor.Range(progress, 0, 10, Hqdn3dService.Name(preset) + " · "), token);
                direct = times.Length > 0 && times.Select((time, index) => Math.Abs(time - index / fps)).All(error => error <= .0011);
            }
            var sourcePath = direct ? media.Path : Path.Combine(directory, "source.mkv");
            var cachePath = Path.Combine(directory, "source.bsindex");
            if (direct) sourceCache.RestoreBestSource(media.Path, cachePath);
            if (!direct)
            {
                var decode = NewProcess(ExportToolPaths.Ffmpeg);
                Add(decode, "-hide_banner", "-loglevel", "error", "-y", "-ss", Hqdn3dService.Format(seekFrame / fps),
                    "-i", media.Path, "-map", "0:v:0", "-an", "-frames:v", (warmup + count + 3).ToString(),
                    "-c:v", "ffv1", "-level", "3", sourcePath);
                ExportProgressMonitor.EnableFfmpeg(decode);
                var sourceFrames = Math.Min(warmup + count + 3, Math.Max(1, Math.Ceiling(media.DurationSeconds * fps) - seekFrame));
                var decodeStage = new ExportProgressMonitor.Stage(sourceFrames, "Decoding denoise source",
                    ExportProgressMonitor.Range(progress, 10, 20, Hqdn3dService.Name(preset) + " · "));
                decodeStage.Start();
                using (var source = Process.Start(decode) ?? throw new InvalidOperationException("Could not decode the denoise source."))
                {
                    using var stop = token.Register(() => Kill(source));
                    var errors = source.StandardError.ReadToEndAsync(token);
                    var updates = ExportProgressMonitor.ReadFfmpegAsync(source.StandardOutput, decodeStage, token);
                    await Task.WhenAll(source.WaitForExitAsync(token), updates);
                    if (source.ExitCode != 0) throw new InvalidOperationException("Denoise source decoding failed: " + await errors);
                }
            }

            string? profilePath = null;
            if (preset == Hqdn3dPreset.NoiseProfile)
            {
                profilePath = Path.Combine(directory, "profile.json");
                await File.WriteAllTextAsync(profilePath, NoiseProfileService.Load(tools?.NoiseProfile)
                    ?? throw new InvalidOperationException("This clip has no noise profile. Use Measure noise here first."), token);
            }
            var scriptPath = Path.Combine(directory, "denoise.vpy");
            await File.WriteAllTextAsync(scriptPath, Script(sourcePath, media.FieldOrder, preset, warmup, count,
                direct ? seekFrame : null, warmup + count + 3, cachePath, profilePath), token);
            var vsInfo = NewProcess(tools?.VspipePath ?? ExportToolPaths.Vspipe);
            vsInfo.RedirectStandardOutput = true;
            vsInfo.Environment["VAPOURSYNTH_EXTRA_PLUGIN_PATH"] = tools?.ExtraPluginPath ?? ExportToolPaths.Plugins;
            vsInfo.Environment["PYTHONPATH"] = tools?.PythonModulePath ?? ExportToolPaths.PythonModules;
            Add(vsInfo, "--progress", "-c", "y4m", scriptPath, "-");
            var encodeInfo = NewProcess(ExportToolPaths.Ffmpeg);
            encodeInfo.RedirectStandardInput = true;
            var field = Hqdn3dService.IsInterlaced(media.FieldOrder)
                ? Hqdn3dService.BottomFirst(media.FieldOrder) ? "bff" : "tff" : "prog";
            Add(encodeInfo, "-hide_banner", "-loglevel", "error", "-y", "-i", "pipe:0", "-an",
                "-vf", "setfield=" + field, "-c:v", "ffv1", "-level", "3", outputPath);
            using var vs = Process.Start(vsInfo) ?? throw new InvalidOperationException("Could not start SMDegrain / VapourSynth.");
            Process encoder;
            try { encoder = Process.Start(encodeInfo) ?? throw new InvalidOperationException("Could not start the denoise encoder."); }
            catch { Kill(vs); throw; }
            using var encoderLifetime = encoder;
            using var registration = token.Register(() => { Kill(vs); Kill(encoder); });
            var filteringProgress = ExportProgressMonitor.Range(progress, 20, 100);
            filteringProgress.Report(new ExportProgress(0, Hqdn3dService.Name(preset), "Indexing denoise source / preparing filters · stage ETA calculating…", true));
            var vsErrors = ExportProgressMonitor.ReadVapourSynthAsync(vs.StandardError, count,
                Hqdn3dService.Name(preset), filteringProgress, token);
            var encoderErrors = encoder.StandardError.ReadToEndAsync();
            try
            {
                try
                {
                    await vs.StandardOutput.BaseStream.CopyToAsync(encoder.StandardInput.BaseStream, token);
                    encoder.StandardInput.Close();
                }
                catch (IOException)
                {
                    // The encoder quit (a full drive, for one): report its own error, not "Broken pipe".
                    Kill(vs);
                    await encoder.WaitForExitAsync(token);
                    throw new InvalidOperationException(DenoiseWriteFailure(outputPath, await encoderErrors));
                }
                await Task.WhenAll(vs.WaitForExitAsync(token), encoder.WaitForExitAsync(token));
                if (vs.ExitCode != 0 || encoder.ExitCode != 0)
                    throw new InvalidOperationException($"SMDegrain preparation failed:\n{await vsErrors}\n{await encoderErrors}");
            }
            finally { Kill(vs); Kill(encoder); }
            if (direct) sourceCache.StoreBestSource(media.Path, cachePath);
            return await new FfprobeService().ProbeAsync(outputPath, token);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    internal static string DenoiseWriteFailure(string outputPath, string encoderErrors)
    {
        var message = "Writing the denoised video failed";
        try
        {
            var drive = new DriveInfo(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
            message += $" ({drive.AvailableFreeSpace / 1e9:0.#} GB free on the output drive)";
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException) { }
        return message + ": " + (string.IsNullOrWhiteSpace(encoderErrors) ? "the encoder stopped." : encoderErrors.Trim());
    }

    private static string Script(string sourcePath, string fieldOrder, Hqdn3dPreset preset, long warmup, long count,
        long? directFirst = null, long sourceCount = 0, string? cachePath = null, string? profilePath = null)
    {
        var (radius, sad, chromaSad, limit, chromaLimit) = preset switch
        {
            Hqdn3dPreset.MotionLight => (2, 200, 300, 8, 12),
            Hqdn3dPreset.MotionStrong or Hqdn3dPreset.RfStrong => (3, 650, 900, 32, 48),
            _ => (3, 400, 600, 16, 24)
        };
        var interlaced = Hqdn3dService.IsInterlaced(fieldOrder);
        var spectral = preset == Hqdn3dPreset.RfStrong ? $$"""
            if not hasattr(core, "stax_dfttest") and not hasattr(core, "dfttest"):
                raise vs.Error("RF Strong requires DFTTest. Run tools/install-dfttest-threadsafe.sh or choose SMDegrain Strong.")
            if {{(interlaced ? "True" : "False")}}:
                clip = core.std.SeparateFields(clip, tff={{(Hqdn3dService.BottomFirst(fieldOrder) ? "False" : "True")}})
            # Spatial only: do not mix unaligned neighbouring frames or opposite field parities.
            clip = spectral_filter.DFTTest(clip, sigma=8.0, tbsize=1, sbsize=16, sosize=12, planes=[0])
            if clip.format.num_planes > 1:
                clip = spectral_filter.DFTTest(clip, sigma=16.0, tbsize=1, sbsize=16, sosize=12, planes=[1, 2])
            if {{(interlaced ? "True" : "False")}}:
                clip = havsfunc.Weave(clip, tff={{(Hqdn3dService.BottomFirst(fieldOrder) ? "False" : "True")}})
            """ : string.Empty;
        return $$"""
            import sys
            import vapoursynth as vs
            import havsfunc
            core = vs.core
            # Only our synchronized plugin permits parallel RF Strong. Keep legacy/custom
            # installations safe: the original DFTTest v1.1 races its worker-buffer maps.
            safe_spectral = hasattr(core, "stax_dfttest")
            core.num_threads = {{(preset is Hqdn3dPreset.RfStrong or Hqdn3dPreset.NoiseProfile ? "min(core.num_threads, 8) if safe_spectral else 1" : "min(core.num_threads, 8)")}}
            spectral_filter = core.stax_dfttest if safe_spectral else getattr(core, "dfttest", None)
            core.max_cache_size = 512
            clip = core.bs.VideoSource(source={{JsonSerializer.Serialize(sourcePath)}}, track=0, cachemode=2, cachepath={{JsonSerializer.Serialize(cachePath ?? sourcePath + ".bsindex")}})
            {{(directFirst is { } first ? $"clip = core.std.Trim(clip, first={first}, last=min(clip.num_frames - 1, {first + sourceCount - 1}))" : string.Empty)}}
            original_format = clip.format
            if clip.format.color_family == vs.RGB:
                clip = core.resize.Bicubic(clip, format=vs.YUV444P16, matrix_s="709" if clip.height > 576 else "470bg")
            elif clip.format.sample_type == vs.FLOAT:
                fmt = core.query_video_format(clip.format.color_family, vs.INTEGER, 16, clip.format.subsampling_w, clip.format.subsampling_h)
                clip = core.resize.Point(clip, format=fmt.id)
            clip = core.std.SetFieldBased(clip, {{(interlaced ? Hqdn3dService.BottomFirst(fieldOrder) ? 1 : 2 : 0)}})
            # Small pictures need padding for MVTools' refinement blocks. Remove it afterwards.
            w, h = clip.width, clip.height
            pad_w, pad_h = (-w) % 16, (-h) % 16
            if pad_w or pad_h:
                clip = core.std.AddBorders(clip, right=pad_w, bottom=pad_h)
            {{(profilePath is null ? $$"""
            clip = havsfunc.SMDegrain(clip, tr={{radius}}, thSAD={{sad}}, thSADC={{chromaSad}},
                RefineMotion=True, contrasharp=False, interlaced={{(interlaced ? "True" : "False")}},
                tff={{(Hqdn3dService.BottomFirst(fieldOrder) ? "False" : "True")}}, prefilter=1,
                limit={{limit}}, limitc={{chromaLimit}}, thSCD1=400, thSCD2=130)
            """ : $$"""
            sys.path.insert(0, {{JsonSerializer.Serialize(NoiseProfileService.ModuleDirectory())}})
            import noise_profile
            clip = noise_profile.denoise(clip, {{JsonSerializer.Serialize(profilePath)}}, "{{(interlaced ? Hqdn3dService.BottomFirst(fieldOrder) ? "bff" : "tff" : "prog")}}", getattr(spectral_filter, "DFTTest", None))
            """)}}
            {{spectral}}
            if pad_w or pad_h:
                clip = core.std.CropAbs(clip, w, h)
            # RGB/float inputs stay in integer YUV for the Y4M/FFV1 pipeline.
            # Native integer YUV inputs retain their original format throughout.
            clip = core.std.Trim(clip, first={{warmup}}, last=min(clip.num_frames - 1, {{warmup + count - 1}}))
            clip.set_output()
            """;
    }

    private static ProcessStartInfo NewProcess(string executable) => new(executable)
    {
        UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
    };
    private static void Add(ProcessStartInfo info, params string[] args)
    {
        foreach (var arg in args) info.ArgumentList.Add(arg);
    }
    private static void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
    }
}
