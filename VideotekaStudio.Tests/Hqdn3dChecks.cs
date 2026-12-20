using System.Diagnostics;
using System.Text.Json;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

internal static class Hqdn3dChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static async Task<byte[]> RunAsync(params string[] args)
    {
        var info = new ProcessStartInfo(VideotekaStudio.App.Models.ExportToolPaths.Ffmpeg) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var errors = process.StandardError.ReadToEndAsync();
        using var output = new MemoryStream();
        await process.StandardOutput.BaseStream.CopyToAsync(output);
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new Exception(await errors);
        return output.ToArray();
    }

    public static async Task RunAsync()
    {
        Check(JsonSerializer.Deserialize<ProjectClipState>("{}")!.Denoise == Hqdn3dPreset.Off,
            "Existing projects must not acquire denoising automatically.");
        Check(Hqdn3dService.Filter(Hqdn3dPreset.Off, "tb") == "null" &&
              Hqdn3dService.Filter(Hqdn3dPreset.Light, "progressive") == "hqdn3d=2:1.5:3:2.25" &&
              Hqdn3dService.Filter(Hqdn3dPreset.Medium, "bt").Contains("first_field=bottom"),
            "Presets must retain the FFmpeg parameter order and use the correct field order.");
        var saved = JsonSerializer.Deserialize<ProjectClipState>(JsonSerializer.Serialize(new ProjectClipState { Denoise = Hqdn3dPreset.Strong }))!;
        Check(saved.Denoise == Hqdn3dPreset.Strong && Hqdn3dService.Normalize((Hqdn3dPreset)999) == Hqdn3dPreset.Off,
            "Project/history snapshots must preserve denoising, while unknown values fall back to Off.");
        var directory = Path.Combine(Path.GetTempPath(), $"videoteka-hqdn3d-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "fields.mkv");
            await RunAsync("-v", "error", "-f", "lavfi", "-i",
                "nullsrc=s=64x48:r=25:d=0.6,geq=lum='if(mod(Y,2),190,60)+random(1)*12':cb=128:cr=128",
                "-vf", "format=yuv422p10le,setfield=tff", "-c:v", "ffv1", path);
            var media = await new FfprobeService().ProbeAsync(path);
            var output = Path.Combine(directory, "denoised.mkv");
            var filtered = await Hqdn3dService.PrepareAsync(media, .2, .24, Hqdn3dPreset.Strong, output, CancellationToken.None);
            Check(Math.Abs(filtered.DurationSeconds - .24) < .025 && filtered.Width == 64 && filtered.Height == 48 &&
                  Math.Abs(filtered.FramesPerSecond - 25) < .01 && Hqdn3dService.IsInterlaced(filtered.FieldOrder),
                $"HQDN3D must preserve field order, dimensions and clip timing (got {filtered.DurationSeconds}s, {filtered.FramesPerSecond}fps, {filtered.FieldOrder}).");
            var bottom = await Hqdn3dService.PrepareAsync(media with { FieldOrder = "bt" }, .2, .24,
                Hqdn3dPreset.Light, Path.Combine(directory, "bottom.mkv"), CancellationToken.None);
            Check(Hqdn3dService.BottomFirst(bottom.FieldOrder), "Bottom-field-first inputs must remain bottom-field-first for QTGMC.");
            var input = await RunAsync("-v", "error", "-ss", "0.2", "-i", path, "-frames:v", "1", "-pix_fmt", "gray", "-f", "rawvideo", "pipe:1");
            var pixels = await RunAsync("-v", "error", "-i", output, "-frames:v", "1", "-pix_fmt", "gray", "-f", "rawvideo", "pipe:1");
            double Mean(byte[] bytes, int parity) => Enumerable.Range(0, bytes.Length).Where(index => index / 64 % 2 == parity).Average(index => (double)bytes[index]);
            double Variance(byte[] bytes, int parity)
            {
                var mean = Mean(bytes, parity);
                return Enumerable.Range(0, bytes.Length).Where(index => index / 64 % 2 == parity).Average(index => Math.Pow(bytes[index] - mean, 2));
            }
            Check(Mean(pixels, 1) - Mean(pixels, 0) > 100 && Math.Abs(Mean(input, 0) - Mean(pixels, 0)) < 5,
                "Field-safe denoising must not mix the bright odd field with the dark even field.");
            Check(Variance(pixels, 0) < Variance(input, 0) * .8,
                "HQDN3D must measurably reduce noise within the same field.");
            using var preview = new PreviewPlayer();
            PreviewFrameEventArgs? still = null;
            preview.FrameReady += (_, frame) => still = frame;
            await preview.ShowFrameAsync(path, .2, 64, 48, denoise: Hqdn3dPreset.Strong, fieldOrder: media.FieldOrder);
            Check(still is { IsStillFrame: true, PositionSeconds: .2 }, "Paused preview must decode the requested denoised frame with temporal warmup.");
            await preview.PlayAsync(path, .2, .32, 25, 64, 48, [],
                denoise: Hqdn3dPreset.Strong, fieldOrder: media.FieldOrder).WaitAsync(TimeSpan.FromSeconds(5));
            Check(still is { IsStillFrame: false } && !preview.IsPlaying, "HQDN3D playback must advance and finish normally.");
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            try
            {
                await Hqdn3dService.PrepareAsync(media, 0, .4, Hqdn3dPreset.Light, Path.Combine(directory, "canceled.mkv"), canceled.Token);
                throw new Exception("Canceled HQDN3D preparation was not canceled.");
            }
            catch (OperationCanceledException) { }
            Console.WriteLine("PASS: actual FFmpeg HQDN3D noise reduction, independent fields, warmup/trim timing, 10-bit FFV1 preparation, still/live preview, cancellation, presets and saved state.");
        }
        finally { Directory.Delete(directory, true); }
    }
}
