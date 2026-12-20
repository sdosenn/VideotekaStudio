using System.Diagnostics;
using System.Text.Json;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

internal static class MotionDenoiseChecks
{
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }

    private static async Task<byte[]> Run(string executable, params string[] arguments)
    {
        var info = new ProcessStartInfo(executable) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in arguments) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var errors = process.StandardError.ReadToEndAsync();
        using var data = new MemoryStream();
        await process.StandardOutput.BaseStream.CopyToAsync(data);
        await process.WaitForExitAsync();
        Check(process.ExitCode == 0, await errors);
        return data.ToArray();
    }

    public static async Task RunAsync(bool integration)
    {
        foreach (var preset in new[] { Hqdn3dPreset.MotionLight, Hqdn3dPreset.MotionMedium, Hqdn3dPreset.MotionStrong, Hqdn3dPreset.RfStrong })
        {
            var state = JsonSerializer.Deserialize<ProjectClipState>(JsonSerializer.Serialize(new ProjectClipState { Denoise = preset }))!;
            Check(state.Denoise == preset && !Hqdn3dService.IsMotion(Hqdn3dService.PlaybackProxy(preset)),
                "Motion denoise must survive saved projects / undo and select an explicit fast playback proxy.");
        }
        if (!integration) return;
        var directory = Path.Combine(Path.GetTempPath(), "videoteka-motion-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            const int width = 128, height = 96, frames = 20;
            var clean = new ushort[width * height * 2 * frames];
            var noisy = new ushort[clean.Length];
            var random = new Random(721);
            for (var frame = 0; frame < frames; frame++)
            {
                for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    // Independent fields, a moving sharp object, and a hard cut halfway through.
                    var value = frame < 10 ? (y % 2 == 0 ? 50 : 150) : (y % 2 == 0 ? 90 : 190);
                    if (x >= 16 + frame * 2 && x < 40 + frame * 2 && y >= 24 && y < 72) value += 35;
                    var index = frame * width * height * 2 + y * width + x;
                    clean[index] = (ushort)(value * 4);
                    noisy[index] = (ushort)(value * 4 + random.Next(-80, 81));
                }
                for (var i = width * height; i < width * height * 2; i++)
                {
                    var index = frame * width * height * 2 + i;
                    clean[index] = 512;
                    noisy[index] = (ushort)(512 + random.Next(-80, 81));
                }
            }
            var bytes = new byte[noisy.Length * 2];
            Buffer.BlockCopy(noisy, 0, bytes, 0, bytes.Length);
            var raw = Path.Combine(directory, "noisy.raw");
            await File.WriteAllBytesAsync(raw, bytes);
            var path = Path.Combine(directory, "noisy.mkv");
            await Run(VideotekaStudio.App.Models.ExportToolPaths.Ffmpeg, "-v", "error", "-f", "rawvideo", "-pixel_format", "yuv422p10le", "-video_size", "128x96",
                "-framerate", "25", "-i", raw, "-vf", "setfield=tff", "-c:v", "ffv1", path);
            var media = await new FfprobeService().ProbeAsync(path);
            foreach (var preset in new[] { Hqdn3dPreset.MotionStrong, Hqdn3dPreset.RfStrong })
            foreach (var order in new[] { "tb", "bt", "progressive" })
            {
                var output = Path.Combine(directory, preset + "-" + order + ".mkv");
                var result = await Hqdn3dService.PrepareAsync(media with { FieldOrder = order }, .12, .52,
                    preset, output, CancellationToken.None, allowDirectSource: true);
                var indexDirectory = new VideoSourceCache().PathFor(path, ".bsindex");
                Check(Directory.Exists(indexDirectory) && Directory.EnumerateFiles(indexDirectory, "*", SearchOption.AllDirectories).Any(),
                    "Direct FFV1 export must publish the real completed BestSource index subtree for reuse.");
                Check(Math.Abs(result.DurationSeconds - .52) < .025 && Math.Abs(result.FramesPerSecond - 25) < .01,
                    "Motion denoise must preserve clip duration and frame rate.");
                if (order != "progressive") Check(Hqdn3dService.BottomFirst(result.FieldOrder) == (order == "bt"), "Field dominance changed.");
                var probe = System.Text.Encoding.UTF8.GetString(await Run(VideotekaStudio.App.Models.ExportToolPaths.Ffprobe, "-v", "error", "-select_streams", "v:0",
                    "-show_entries", "stream=pix_fmt", "-of", "csv=p=0", output));
                Check(probe.Trim() == "yuv422p10le", "Denoise must retain 10-bit 4:2:2 precision.");
                if (order == "progressive") continue; // Alternating-field fixture is intentionally not progressive content.
                var pixels = await Run(VideotekaStudio.App.Models.ExportToolPaths.Ffmpeg, "-v", "error", "-i", output, "-pix_fmt", "yuv422p10le", "-f", "rawvideo", "pipe:1");
                var actual = new ushort[pixels.Length / 2];
                Buffer.BlockCopy(pixels, 0, actual, 0, pixels.Length);
                Check(actual.Length == width * height * 2 * 13, "Motion denoise must output exactly the requested frames.");
                double mse = 0, sourceMse = 0, movingMse = 0, movingSourceMse = 0;
                long movingCount = 0;
                for (var i = 0; i < actual.Length; i++)
                {
                    var originalIndex = i + 3 * width * height * 2;
                    var error = Math.Pow(actual[i] - clean[originalIndex], 2);
                    var sourceError = Math.Pow(noisy[originalIndex] - clean[originalIndex], 2);
                    mse += error; sourceMse += sourceError;
                    var within = i % (width * height * 2);
                    var x = within % width; var y = within / width;
                    if (within < width * height && x is >= 16 and < 80 && y is >= 24 and < 72)
                    { movingMse += error; movingSourceMse += sourceError; movingCount++; }
                }
                Console.WriteLine($"{preset} {order}: total MSE {mse / actual.Length:0.0} vs noisy {sourceMse / actual.Length:0.0}; moving MSE {movingMse / movingCount:0.0} vs {movingSourceMse / movingCount:0.0}");
                Check(mse < sourceMse * .65 && movingMse < movingSourceMse * .8,
                    "Motion denoise must improve reconstruction of the noisy moving source, including edges and scene cuts.");
            }
            using var preview = new PreviewPlayer();
            PreviewFrameEventArgs? frameReady = null;
            preview.FrameReady += (_, frame) => frameReady = frame;
            await preview.ShowFrameAsync(path, .24, width, height, denoise: Hqdn3dPreset.MotionMedium, fieldOrder: media.FieldOrder);
            Check(frameReady is { IsStillFrame: true, PositionSeconds: .24 } && frameReady.SourcePath == path,
                "Full-quality paused preview must retain the original source identity and requested timeline position.");
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            try
            {
                await Hqdn3dService.PrepareAsync(media, 0, .2, Hqdn3dPreset.MotionStrong, Path.Combine(directory, "cancel.mkv"), cancellation.Token);
                throw new Exception("Canceled motion denoise ran anyway.");
            }
            catch (OperationCanceledException) { }
            Console.WriteLine("PASS: real SMDegrain motion/detail reconstruction, scene cut, TFF/BFF/progressive, 10-bit 4:2:2, trim duration, paused preview and cancellation.");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
