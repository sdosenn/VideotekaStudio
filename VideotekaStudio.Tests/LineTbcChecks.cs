using System.Diagnostics;
using System.Text.Json;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

internal static class LineTbcChecks
{
    private const int Width = 720;
    private const int Height = 576;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    // Distinct even/odd field colours and detailed horizontal structure make
    // accidental vertical blending or damaged interior pixels observable.
    private static byte[] Frame(int commonShift = 0, bool rowJitter = true)
    {
        var frame = new byte[Width * Height * 4];
        for (var row = 0; row < Height; row++)
        {
            for (var x = 0; x < Width; x++) frame[(row * Width + x) * 4 + 3] = 255;
            var shift = commonShift + (rowJitter ? (row & 1) == 0 ? 4 : -4 : 0);
            for (var x = 16; x < Width - 16; x++)
            {
                var target = x + shift;
                if (target < 0 || target >= Width) continue;
                var offset = (row * Width + target) * 4;
                frame[offset] = (byte)(40 + x % 70);
                frame[offset + 1] = (byte)((row & 1) == 0 ? 120 : 170);
                frame[offset + 2] = (byte)(50 + x % 100);
            }
        }
        return frame;
    }

    public static async Task RunAsync(bool integration)
    {
        var settings = new LineTbcSettings { Enabled = true, BottomGuardLines = 12 };
        var preferences = new LiveCapturePreferences { LineTbc = settings with { MaximumShift = 24, BlackThreshold = 20 } };
        var restoredPreferences = JsonSerializer.Deserialize<LiveCapturePreferences>(JsonSerializer.Serialize(preferences))!;
        Check(restoredPreferences.LineTbc == preferences.LineTbc &&
            !JsonSerializer.Deserialize<LiveCapturePreferences>("{}")!.LineTbc.Enabled,
            "Line TBC settings must persist while remaining disabled for older preference files.");
        var processor = new SoftwareLineTbc(settings);
        var input = Frame();
        var original = (byte[])input.Clone();
        var expected = Frame(rowJitter: false);
        var stats = processor.ProcessBgra(input, Width, Height);
        Check(stats.ReferenceLocked && stats.CorrectedLines == Height - 12 && stats.MaximumAppliedShift == 4,
            "The processor must identify the side borders and correct each trusted line in both fields.");
        Check(input.AsSpan(0, (Height - 12) * Width * 4).SequenceEqual(expected.AsSpan(0, (Height - 12) * Width * 4)),
            "Line alignment must restore the image pixel-for-pixel without blending interlaced fields.");
        Check(input.AsSpan((Height - 12) * Width * 4).SequenceEqual(original.AsSpan((Height - 12) * Width * 4)),
            "The head-switch guard must leave excluded bottom lines unchanged.");
        var shifted = Frame(commonShift: 6);
        var shiftedStats = processor.ProcessBgra(shifted, Width, Height);
        Check(shiftedStats.ReferenceLeft == stats.ReferenceLeft &&
            shifted.AsSpan(0, (Height - 12) * Width * 4).SequenceEqual(expected.AsSpan(0, (Height - 12) * Width * 4)),
            "A later frame shift must be corrected against the locked reference rather than moving the target.");
        var dark = new byte[Width * Height * 4];
        var darkOriginal = (byte[])dark.Clone();
        Check(processor.ProcessBgra(dark, Width, Height).CorrectedLines == 0 && dark.SequenceEqual(darkOriginal),
            "Dark frames with ambiguous borders must not be distorted.");
        var noBorders = Enumerable.Repeat((byte)120, Width * Height * 4).ToArray();
        var noBordersOriginal = (byte[])noBorders.Clone();
        Check(processor.ProcessBgra(noBorders, Width, Height).CorrectedLines == 0 && noBorders.SequenceEqual(noBordersOriginal),
            "Edge-to-edge pictures must remain unchanged when no reliable black borders exist.");
        var darkObject = Frame(rowJitter: false);
        for (var row = 0; row < Height; row++)
            for (var x = 16; x < 40; x++)
                darkObject.AsSpan((row * Width + x) * 4, 3).Clear();
        var darkObjectOriginal = (byte[])darkObject.Clone();
        Check(processor.ProcessBgra(darkObject, Width, Height).CorrectedLines == 0 && darkObject.SequenceEqual(darkObjectOriginal),
            "A dark object at one edge must not be mistaken for matching displacement of both side borders.");
        var limited = new SoftwareLineTbc(settings with { MaximumShift = 2 });
        limited.UseReference(processor.GetReference()!);
        var excessive = Frame(commonShift: 6, rowJitter: false);
        var excessiveOriginal = (byte[])excessive.Clone();
        Check(limited.ProcessBgra(excessive, Width, Height).CorrectedLines == 0 && excessive.SequenceEqual(excessiveOriginal),
            "The maximum-shift limit must prevent larger corrections.");
        var seeded = new SoftwareLineTbc(settings);
        seeded.UseReference(processor.GetReference()!);
        var firstRecordedFrame = Frame(commonShift: 6);
        Check(seeded.ProcessBgra(firstRecordedFrame, Width, Height).ReferenceLeft == stats.ReferenceLeft,
            "Recording must inherit the preview reference rather than choosing a different alignment target.");
        processor.ResetReference();
        Check(Math.Abs(processor.ProcessBgra(Frame(commonShift: 6), Width, Height).ReferenceLeft - 22) < 0.01,
            "Re-lock must establish a new reference from the current frame.");
        var timer = Stopwatch.StartNew();
        var reusable = new byte[original.Length];
        for (var frame = 0; frame < 60; frame++)
        {
            original.CopyTo(reusable, 0);
            seeded.ProcessBgra(reusable, Width, Height);
        }
        Console.WriteLine($"PASS: line TBC per-row alignment, field preservation, frame jitter, ambiguous borders, shift limits, head-switch guard, reference transfer/reset; {timer.Elapsed.TotalMilliseconds / 60:0.00} ms/frame at 720x576.");
        if (integration) await CheckRecordingAsync(settings);
    }

    private static async Task CheckRecordingAsync(LineTbcSettings settings)
    {
        var directory = Path.Combine(Path.GetTempPath(), "videoteka-line-tbc-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            var sourcePath = Path.Combine(directory, "jittered.bgra");
            await using (var stream = File.Create(sourcePath))
                for (var frame = 0; frame < 40; frame++) await stream.WriteAsync(Frame(frame % 3 * 2));
            var outputPath = Path.Combine(directory, "corrected.mkv");
            var mode = new CaptureVideoMode("YUYV", "yuyv422", Width, Height, 25) { Interlaced = true };
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var frames = 0;
            await using var capture = SoftwareLineTbcCapture.Start(new CaptureVideoInput(sourcePath, "Synthetic VHS", [mode]),
                mode, new CaptureAudioInput("Synthetic audio"), outputPath, -12, settings,
                videoInput: info => LiveCaptureSession.Add(info, "-re", "-f", "rawvideo", "-pixel_format", "bgra",
                    "-video_size", $"{Width}x{Height}", "-framerate", "25", "-i", sourcePath),
                audioInput: info => LiveCaptureSession.Add(info, "-re", "-f", "lavfi", "-i", "sine=frequency=1000:sample_rate=48000"));
            capture.FrameReady += (_, frame) =>
            {
                Check(frame.LineTbc is { ReferenceLocked: true, CorrectedLines: > 0 },
                    "The recording preview must expose the same corrected full-resolution frames sent to the encoder.");
                if (Interlocked.Increment(ref frames) >= 8) ready.TrySetResult();
            };
            try { await ready.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
            catch (TimeoutException)
            {
                var errors = await capture.StopAsync();
                throw new Exception("Line TBC recording did not produce preview frames: " + errors);
            }
            await capture.StopAsync();
            using var probe = Start(VideotekaStudio.App.Models.ExportToolPaths.Ffprobe, "-v", "error", "-show_streams", "-show_frames", "-show_format", "-of", "json", outputPath);
            var probeJson = await probe.StandardOutput.ReadToEndAsync();
            var probeErrors = await probe.StandardError.ReadToEndAsync();
            await probe.WaitForExitAsync();
            Check(probe.ExitCode == 0, "The corrected capture must be readable: " + probeErrors);
            using var document = JsonDocument.Parse(probeJson);
            var streams = document.RootElement.GetProperty("streams").EnumerateArray().ToArray();
            var video = streams.Single(stream => stream.GetProperty("codec_type").GetString() == "video");
            var audio = streams.Single(stream => stream.GetProperty("codec_type").GetString() == "audio");
            Check(video.GetProperty("codec_name").GetString() == "ffv1" &&
                audio.GetProperty("codec_name").GetString() == "pcm_s16le", "Corrected video must be lossless FFV1 with captured PCM audio.");
            var videoFrame = document.RootElement.GetProperty("frames").EnumerateArray()
                .First(frame => frame.GetProperty("media_type").GetString() == "video");
            Check(videoFrame.GetProperty("interlaced_frame").GetInt32() == 1 &&
                videoFrame.GetProperty("top_field_first").GetInt32() == 1,
                "Decoded recording frames must retain interlaced, top-field-first metadata.");
            var videoStart = double.Parse(video.GetProperty("start_time").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
            var audioStart = double.Parse(audio.GetProperty("start_time").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
            Check(Math.Abs(videoStart - audioStart) <= 0.04, "Audio and corrected video must start within one frame of each other.");
            using var decode = Start(VideotekaStudio.App.Models.ExportToolPaths.Ffmpeg, "-hide_banner", "-loglevel", "error", "-i", outputPath,
                "-map", "0:v:0", "-frames:v", "1", "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1");
            var decodeErrors = decode.StandardError.ReadToEndAsync();
            using var pixels = new MemoryStream();
            await decode.StandardOutput.BaseStream.CopyToAsync(pixels);
            await decode.WaitForExitAsync();
            Check(decode.ExitCode == 0, "Corrected capture decode failed: " + await decodeErrors);
            var expected = Frame(rowJitter: false);
            Check(pixels.ToArray().AsSpan(0, (Height - 12) * Width * 4).SequenceEqual(expected.AsSpan(0, (Height - 12) * Width * 4)),
                "The saved file must contain the corrected rows pixel-for-pixel, rather than just a corrected preview.");
            Check(!File.Exists(outputPath + ".line-tbc-audio.mka"), "Successful finalization must remove intermediate audio.");
            Console.WriteLine($"PASS: full line TBC capture/encode/finalize path with {frames} processed frames, lossless corrected pixels, TFF metadata, PCM audio, and aligned stream starts.");
            var silentReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var silentPath = Path.Combine(directory, "silent.mkv");
            await using (var silentCapture = SoftwareLineTbcCapture.Start(new CaptureVideoInput(sourcePath, "Synthetic VHS", [mode]),
                mode, new CaptureAudioInput("No audio", true), silentPath, -12, settings,
                videoInput: info => LiveCaptureSession.Add(info, "-re", "-f", "rawvideo", "-pixel_format", "bgra",
                    "-video_size", $"{Width}x{Height}", "-framerate", "25", "-i", sourcePath)))
            {
                silentCapture.FrameReady += (_, _) => silentReady.TrySetResult();
                await silentReady.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await silentCapture.StopAsync();
                Check(File.Exists(silentPath) && new FileInfo(silentPath).Length > 0 &&
                    !File.Exists(silentPath + ".line-tbc-audio.mka"), "No-audio capture must finalize without an audio intermediate.");
            }
            await using (var failedCapture = SoftwareLineTbcCapture.Start(new CaptureVideoInput(sourcePath, "Invalid input", [mode]),
                mode, new CaptureAudioInput("No audio", true), Path.Combine(directory, "failed.mkv"), -12, settings,
                videoInput: info => LiveCaptureSession.Add(info, "-f", "lavfi", "-i", "videoteka_nonexistent_filter")))
            {
                var deadline = Stopwatch.StartNew();
                while (!failedCapture.ProcessExited && deadline.Elapsed.TotalSeconds < 5) await Task.Delay(20);
                var reportedFailure = false;
                try { await failedCapture.StopAsync(); }
                catch (InvalidOperationException) { reportedFailure = true; }
                Check(reportedFailure, "An invalid capture input must report an error and stop both processes.");
            }
            Console.WriteLine("PASS: line TBC capture without audio and graceful failure/finalization of an invalid source.");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static Process Start(string command, params string[] arguments)
    {
        var info = new ProcessStartInfo(command) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        return Process.Start(info) ?? throw new Exception(command + " could not start.");
    }
}
