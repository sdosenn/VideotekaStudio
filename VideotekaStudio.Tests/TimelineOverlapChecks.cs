using System.Diagnostics;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

internal static class TimelineOverlapChecks
{
    private sealed class ImmediateProgress(Action<ExportProgress> report) : IProgress<ExportProgress>
    {
        public void Report(ExportProgress value) => report(value);
    }
    private static async Task<byte[]> RunAsync(string program, params string[] arguments)
    {
        var info = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        var errors = process.StandardError.ReadToEndAsync();
        using var output = new MemoryStream();
        await process.StandardOutput.BaseStream.CopyToAsync(output);
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new Exception($"{program}: {await errors}");
        return output.ToArray();
    }

    public static async Task RunAsync(bool motionDenoise = false, bool audioDenoise = false, bool desaturate = false, bool deinterlace = true, bool aiUpscale = false, bool testRange = false, bool intro = false)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"videoteka-overlap-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var videoPath = Path.Combine(directory, "blue.mkv");
            var audioPath = Path.Combine(directory, "red-with-tone.mkv");
            await RunAsync("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "color=blue:s=160x128:r=25:d=2",
                "-vf", "format=yuv422p10le", "-c:v", "ffv1", videoPath);
            await RunAsync("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "color=red:s=160x128:r=25:d=3",
                "-f", "lavfi", "-i", audioDenoise
                    ? "aevalsrc=exprs='0.008*(random(1)*2-1)+if(gte(t,0.5),0.125*sin(2*PI*1000*t),0)':s=48000:d=3"
                    : "sine=frequency=1000:sample_rate=48000:duration=3",
                "-c:v", "ffv1", "-c:a", "pcm_s16le", audioPath);
            // Keep the real VapourSynth and FFmpeg paths; replace only GPU encoding with a CPU adapter.
            var encoderPath = Path.Combine(directory, "cpu-encoder.py");
            await File.WriteAllTextAsync(encoderPath, """
                #!/usr/bin/python3
                import os, sys
                args = sys.argv[1:]
                def value(key): return args[args.index(key) + 1]
                cmd = ['ffmpeg', '-v', 'error', '-y', '-f', 'rawvideo', '-pixel_format', 'yuv420p',
                    '-video_size', value('--input-res'), '-r', value('--fps'), '-i', 'pipe:0']
                if '--audio-source' in args:
                    cmd += ['-i', value('--audio-source'), '-map', '0:v', '-map', '1:a', '-c:a', 'copy']
                cmd += ['-c:v', 'ffv1', value('-o')]
                os.execvp(cmd[0], cmd)
                """);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(encoderPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var video = new ProjectClip(new MediaInfo(videoPath, "blue", 160, 128, 25, 2, "ffv1", "tff", "No audio"))
                { HasAudio = false, SourceOut = 2, Brightness = .1, Contrast = .5,
                    Denoise = motionDenoise ? Hqdn3dPreset.RfStrong : Hqdn3dPreset.Medium, Saturation = desaturate ? 0 : 1 };
            if (intro) { video.Intro = IntroEffect.CrtTurnOn; video.IntroDuration = .6; }
            var audio = new ProjectClip(new MediaInfo(audioPath, "tone", 160, 128, 25, 3, "ffv1", "tff", "PCM"))
                { HasVideo = false, TimelineStart = 0.5, SourceIn = 1, SourceOut = 2, AudioIn = 1, AudioOut = 2 };
            string? audioCache = null;
            if (audioDenoise)
            {
                var learned = await AudioDenoiseService.LearnAsync(audioPath, 0, .4, new(), CancellationToken.None);
                audio.AudioDenoise = learned with { Enabled = true };
                audio.AudioGainDb = 3;
            }
            var outputPath = Path.Combine(directory, "composed.mkv");
            var settings = new ExportSettings
            {
                EnableDeinterlace = deinterlace, EnableWatermark = false,
                OutputWidth = aiUpscale ? 320 : 160, OutputHeight = aiUpscale ? 256 : 128, QsvEncPath = encoderPath,
                AiUpscale = new() { Model = aiUpscale ? AiUpscaleModel.RealEsrganGeneral : AiUpscaleModel.Off, Strength = .5 },
                QtgmcPreset = "Fast", SourceMatch = 0, EnableFineSharp = false
            };
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            var denoisePreparations = 0;
            var updates = new List<ExportProgress>();
            var disabledWatermark = Path.Combine(directory, "invalid-watermark.png");
            await File.WriteAllTextAsync(disabledWatermark, "An intentionally invalid image: disabled watermark must never be prepared.");
            await new ExportService().ExportSequenceAsync([video, audio], outputPath, settings, new() { ImagePath = disabledWatermark },
                new ImmediateProgress(value =>
                {
                    lock (updates) updates.Add(value);
                    if (value.Status.Contains(Hqdn3dService.Name(video.Denoise))) denoisePreparations++;
                }), cancellation.Token, rangeStart: testRange ? .25 : null, rangeDuration: testRange ? 1.25 : null);
            if (denoisePreparations == 0) throw new Exception("The video clip's HQDN3D setting was lost when composing the audio and video tracks.");
            if (!updates.Any(value => value.Status.StartsWith("Video 1/1")) ||
                updates.Any(value => value.Status.StartsWith("Video 2/")))
                throw new Exception("A1 starts/ends must not render the unchanged V1 clip multiple times.");
            if (!updates.Any(value => value.Status.Contains(aiUpscale ? "AI upscale + render" : deinterlace ? "QTGMC + render" : "Render") && value.Detail.Contains("frames")) ||
                !updates.Any(value => value.Status.Contains(Hqdn3dService.Name(video.Denoise)) && value.Detail.Contains("frames")) ||
                !updates.Any(value => value.Status.Contains("audio") && value.Detail.Contains("%")) ||
                !updates.Any(value => value.Status.Contains("Joining") && value.Detail.Contains("%")))
                throw new Exception("Export must stream real frame/time progress during denoise, QTGMC, audio and timeline joining.");
            if (updates.Zip(updates.Skip(1)).Any(pair => pair.First.Percent > pair.Second.Percent))
                throw new Exception("Overall export progress must not move backwards between filters or segments.");
            if (audioDenoise)
            {
                if (!updates.Any(value => value.Status.Contains("Audio noise reduction")))
                    throw new Exception("Export lost the A1 clip's audio denoise profile or did not report preparation progress.");
                audioCache = await AudioDenoiseService.GetProcessedPathAsync(audioPath, 3, audio.AudioDenoise, CancellationToken.None);
            }
            var durationText = System.Text.Encoding.UTF8.GetString(await RunAsync("ffprobe", "-v", "error",
                "-show_entries", "format=duration", "-of", "default=nw=1:nk=1", outputPath));
            var duration = double.Parse(durationText.Trim(), System.Globalization.CultureInfo.InvariantCulture);
            var expectedDuration = testRange ? 1.25 : 2;
            if (duration < expectedDuration - .05 || duration > expectedDuration + .15)
                throw new Exception($"Overlapping export duration was {duration}, expected {expectedDuration} seconds.");
            var streamJson = System.Text.Json.JsonDocument.Parse(await RunAsync("ffprobe", "-v", "error", "-select_streams", "v:0", "-count_frames",
                "-show_entries", "stream=r_frame_rate,nb_read_frames", "-of", "json", outputPath));
            var stream = streamJson.RootElement.GetProperty("streams")[0];
            var outputRate = deinterlace ? 50 : 25;
            var outputFrames = int.Parse(stream.GetProperty("nb_read_frames").GetString()!);
            // Half-second A1 boundaries fall between 25 fps source frames. Temporal
            // preparation rounds to whole source frames; allow container audio padding too.
            if (stream.GetProperty("r_frame_rate").GetString() != $"{outputRate}/1" ||
                Math.Abs(outputFrames / (double)outputRate - expectedDuration) > .15)
                throw new Exception($"Export frame rate/count inconsistent: {stream.GetProperty("r_frame_rate").GetString()}, {outputFrames} frames, {duration}s.");
            if (updates.Any(value => value.Status.Contains("Preparing watermark"))) throw new Exception("Disabled watermark was still processed.");
            if (intro)
            {
                var first = await RunAsync("ffmpeg", "-v", "error", "-i", outputPath,
                    "-frames:v", "1", "-pix_fmt", "rgb24", "-f", "rawvideo", "pipe:1");
                var center = (settings.OutputHeight / 2 * settings.OutputWidth + settings.OutputWidth / 2) * 3;
                if (first[center] > 8 || first[center + 1] > 8 || first[center + 2] > 8)
                    throw new Exception("A CRT intro must start the exported clip on a dark tube.");
            }
            var rgb = await RunAsync("ffmpeg", "-v", "error", "-ss", "0.8", "-i", outputPath,
                "-frames:v", "1", "-pix_fmt", "rgb24", "-f", "rawvideo", "pipe:1");
            var pixel = (settings.OutputHeight / 2 * settings.OutputWidth + settings.OutputWidth / 2) * 3;
            var expectedRgb = desaturate ? new byte[] { 98, 98, 98 } : new byte[] { 89, 89, 217 };
            if (aiUpscale)
            {
                // AI can change the image, including clipping this saturated blue fixture
                // to RGB gamut. Export must match the same processed screenshot pipeline.
                settings.Brightness = video.Brightness;
                settings.Contrast = video.Contrast;
                settings.Saturation = video.Saturation;
                settings.Denoise = video.Denoise;
                var still = Path.Combine(directory, "reference.png");
                await new ExportService().RenderStillAsync(video.Media, .8, settings, still, cancellation.Token);
                var reference = await RunAsync("ffmpeg", "-v", "error", "-i", still,
                    "-frames:v", "1", "-pix_fmt", "rgb24", "-f", "rawvideo", "pipe:1");
                expectedRgb = reference.AsSpan(pixel, 3).ToArray();
            }
            if (Enumerable.Range(0, 3).Any(channel => Math.Abs(rgb[pixel + channel] - expectedRgb[channel]) > 10))
                throw new Exception($"Export must keep the V1 image and match its preview brightness/contrast (expected RGB 89,89,217; actual {rgb[pixel]},{rgb[pixel + 1]},{rgb[pixel + 2]}).");
            async Task<double> AudioLevel(string start)
            {
                var pcm = await RunAsync("ffmpeg", "-v", "error", "-ss", start, "-i", outputPath,
                    "-t", "0.15", "-vn", "-ac", "1", "-ar", "48000", "-f", "s16le", "pipe:1");
                var sum = 0d;
                for (var i = 0; i + 1 < pcm.Length; i += 2)
                {
                    var sample = BitConverter.ToInt16(pcm, i) / 32768d;
                    sum += sample * sample;
                }
                return Math.Sqrt(sum / Math.Max(1, pcm.Length / 2));
            }
            // AAC's analysis window can ring slightly before the tone starts.
            // Keep the silence window away from the exact transition and verify
            // the actual onset separately instead of treating pre-echo as a shift.
            var leading = await AudioLevel(testRange ? "0.05" : "0.1");
            var active = await AudioLevel("0.8");
            var trailing = testRange ? 0 : await AudioLevel("1.8");
            if (leading > 0.001 || active < 0.02 || trailing > 0.001)
                throw new Exception($"Export must contain silence, the overlapping source audio, then silence. RMS: leading={leading:0.000000}, active={active:0.000000}, trailing={trailing:0.000000}.");
            var allAudio = await RunAsync("ffmpeg", "-v", "error", "-i", outputPath, "-vn", "-ac", "1", "-ar", "48000", "-f", "s16le", "pipe:1");
            var onsetSample = Enumerable.Range(0, allAudio.Length / 2)
                .FirstOrDefault(sample => Math.Abs(BitConverter.ToInt16(allAudio, sample * 2) / 32768d) > .03, -1);
            var onset = onsetSample / 48000d;
            if (onsetSample < 0 || Math.Abs(onset - (testRange ? .25 : .5)) > .03)
                throw new Exception($"A1 onset shifted: {onset:0.000}s, expected {(testRange ? .25 : .5):0.000}s within AAC precision.");
            if (audioDenoise && await AudioLevel("0.8") < .065)
                throw new Exception("Audio denoise lost the selected A1 clip's +3dB gain or damaged the clean tone.");
            if (audioCache is not null) File.Delete(audioCache);
            if (aiUpscale) Console.WriteLine("PASS: actual GPU AI upscale + cropped timeline test export: model/strength survive settings cloning, A1 timing, image size, FPS and duration preserved.");
            Console.WriteLine($"PASS: actual VapourSynth + FFmpeg 10-bit 4:2:2 {Hqdn3dService.Name(video.Denoise)} overlap export (CPU encoding adapter): one V1 render across A1 boundaries, {expectedDuration}s duration, matching processed image, A1 tone, and silence outside the audio clip.");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
