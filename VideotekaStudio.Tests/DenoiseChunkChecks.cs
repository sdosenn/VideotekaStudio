using System.Diagnostics;
using System.Globalization;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

// Long denoised clips export in chunks so the lossless pre-QTGMC copy stays small. The chunks must
// join into exactly the same frames, in order, as one piece.
internal static class DenoiseChunkChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static async Task RunAsync()
    {
        var run = new TimelineSegment(10.02, 13.22, null, null);
        var chunks = TimelineComposition.SplitLongRuns([run], _ => 1, _ => 25);
        Check(chunks.Count == 4 && chunks[0].Start == 10.02 && chunks[^1].End == 13.22 &&
              chunks.Zip(chunks.Skip(1)).All(pair => pair.First.End == pair.Second.Start) &&
              chunks.SkipLast(1).All(chunk => Math.Abs(chunk.Duration * 25 - Math.Round(chunk.Duration * 25)) < 1e-6),
            "Long runs must split into whole-frame chunks that meet exactly.");
        Check(TimelineComposition.SplitLongRuns([run], _ => null, _ => 25).Single() == run &&
              TimelineComposition.SplitLongRuns([run], _ => 3.2, _ => 25).Single() == run,
            "Runs without denoise or within the limit stay whole.");

        var directory = Path.Combine(Path.GetTempPath(), $"videoteka-chunks-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var limit = ExportService.DenoiseChunkSeconds;
        try
        {
            var source = Path.Combine(directory, "source.mkv");
            await RunAsync("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=160x128:rate=25:duration=3.2",
                "-vf", "format=yuv422p10le", "-c:v", "ffv1", source);
            var encoder = Path.Combine(directory, "cpu-encoder.py");
            await File.WriteAllTextAsync(encoder, """
                #!/usr/bin/python3
                import os, sys
                args = sys.argv[1:]
                def value(key): return args[args.index(key) + 1]
                here = os.path.dirname(os.path.abspath(__file__))
                with open(os.path.join(here, 'calls'), 'a') as calls: calls.write('x')
                # With a 'fail' file present the second encode dies, like a full drive or a lost network share.
                if os.path.exists(os.path.join(here, 'fail')) and os.path.getsize(os.path.join(here, 'calls')) == 2:
                    sys.exit('simulated encoder failure')
                os.execvp('ffmpeg', ['ffmpeg', '-v', 'error', '-y', '-f', 'rawvideo', '-pixel_format', 'yuv420p',
                    '-video_size', value('--input-res'), '-r', value('--fps'), '-i', 'pipe:0', '-c:v', 'ffv1', value('-o')])
                """);
            File.SetUnixFileMode(encoder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var media = await new FfprobeService().ProbeAsync(source);
            async Task<string> Export(double chunkSeconds, string name)
            {
                ExportService.DenoiseChunkSeconds = chunkSeconds;
                var clip = new ProjectClip(media) { HasAudio = false, SourceIn = .2, SourceOut = 3.2, Denoise = Hqdn3dPreset.Medium };
                var output = Path.Combine(directory, name);
                var settings = new ExportSettings { EnableDeinterlace = false, EnableWatermark = false, EnableFineSharp = false,
                    OutputWidth = 160, OutputHeight = 128, QsvEncPath = encoder };
                await new ExportService().ExportSequenceAsync([clip], output, settings, null,
                    new Progress<ExportProgress>(), CancellationToken.None);
                return output;
            }
            var whole = await Export(1000, "whole.mkv");
            // The second of three chunks fails: the first stays finished, and exporting again renders only the other two.
            var calls = Path.Combine(directory, "calls");
            await File.WriteAllTextAsync(Path.Combine(directory, "fail"), "");
            await File.WriteAllTextAsync(calls, "");
            string? failure = null;
            try { await Export(1, "chunked.mkv"); }
            catch (InvalidOperationException error) { failure = error.Message; }
            Check(failure?.Contains("Finished parts are kept (1 of 3)") == true && ExportService.HasResumableParts(Path.Combine(directory, "chunked.mkv")),
                $"A failed export must keep its finished parts: {failure}");
            File.Delete(Path.Combine(directory, "fail"));
            await File.WriteAllTextAsync(calls, "");
            var chunked = await Export(1, "chunked.mkv");
            Check(new FileInfo(calls).Length == 2 && !Directory.Exists(ExportService.ResumeDirectory(chunked)),
                $"Exporting again must render only the unfinished parts ({new FileInfo(calls).Length} rendered) and clean up after.");
            int Frames(string path) => int.Parse(RunAsync("ffprobe", "-v", "error", "-count_frames", "-select_streams", "v:0",
                "-show_entries", "stream=nb_read_frames", "-of", "default=nw=1:nk=1", path).Result.Trim());
            Check(Frames(whole) == 75 && Frames(chunked) == 75, $"Chunked export must keep every frame: {Frames(whole)} vs {Frames(chunked)}.");
            // Frame by frame against the one-piece export: a dropped, repeated or shifted frame would fall far below 30 dB.
            var psnr = await RunAsync("ffmpeg", "-v", "error", "-i", whole, "-i", chunked, "-lavfi",
                "[0:v][1:v]psnr=stats_file=-", "-f", "null", "-");
            var values = psnr.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Split(' ').First(part => part.StartsWith("psnr_avg:"))[9..])
                .Select(value => value == "inf" ? 99 : double.Parse(value, CultureInfo.InvariantCulture)).ToList();
            Check(values.Count == 75 && values.Min() > 30, $"Chunks must join in frame order (lowest PSNR {values.DefaultIfEmpty().Min():0.0} dB).");
        }
        finally
        {
            ExportService.DenoiseChunkSeconds = limit;
            Directory.Delete(directory, recursive: true);
        }
        Console.WriteLine("PASS: Long denoised clips export in frame-exact chunks and continue after a failure.");
    }

    private static async Task<string> RunAsync(string program, params string[] arguments)
    {
        var info = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new Exception($"{program}: {await errors}");
        return await output;
    }
}
