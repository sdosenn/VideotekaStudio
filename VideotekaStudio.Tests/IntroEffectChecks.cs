using System.Diagnostics;
using VideotekaStudio.App.Models;

internal static class IntroEffectChecks
{
    private const int Width = 64;
    private const int Height = 48;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static async Task RunAsync()
    {
        Check(IntroEffects.At(IntroEffect.None, 1, 0).IsFull && IntroEffects.At(IntroEffect.FadeIn, 1, 1).IsFull &&
              IntroEffects.At(IntroEffect.CrtTurnOn, 1, 1.5).IsFull, "Intros must leave the picture untouched once finished.");
        var fade = IntroEffects.At(IntroEffect.FadeIn, 2, 0.5);
        Check(IntroEffects.At(IntroEffect.FadeIn, 2, 0).Level == 0 && Math.Abs(fade.Level - .25) < 1e-9 && fade.Width == 1,
            "Fade in must rise linearly from black over its duration.");
        Check(IntroEffects.At(IntroEffect.CrtTurnOn, 1, 0.1) is { Width: 0, Height: 0 },
            "The CRT tube must stay dark before the picture opens.");
        var opening = IntroEffects.At(IntroEffect.CrtTurnOn, 1, 0.3);
        Check(opening.Level == 1 && opening.Height > opening.Width && opening.Width > 0,
            "The CRT picture must open from the center faster vertically than horizontally.");
        var tall = IntroEffects.At(IntroEffect.CrtTurnOn, 1, 0.3);
        Check(tall.Height == 1 && tall.Width < .5,
            "The CRT picture must reach full height much sooner than full width.");
        Check(IntroEffects.VapourSynthFilter(IntroEffect.FadeIn, 1, 1.2, 25) == string.Empty &&
              IntroEffects.VapourSynthFilter(IntroEffect.None, 1, 0, 25) == string.Empty,
            "Segments that start after the intro, or clips without one, must not add filters.");
        Check(IntroEffects.ClampDuration(double.NaN) == 1 && IntroEffects.Normalize((IntroEffect)42) == IntroEffect.None,
            "Invalid saved intro values must fall back to defaults.");

        if (!File.Exists(ExportToolPaths.Vspipe))
        {
            Console.WriteLine("SKIP: intro VapourSynth rendering (vspipe not installed).");
            return;
        }
        var crt = await RenderAsync(IntroEffect.CrtTurnOn, 0);
        Check(crt[0].All(value => value == 16), "CRT export must start with a black frame.");
        var (litWidth, litHeight) = LitSize(crt[4]);
        Check(Luma(crt[4], Width / 2, Height / 2) > 200 && Luma(crt[4], 0, 0) == 16 &&
              (double)litHeight / Height > (double)litWidth / Width,
            "CRT export must show a centered window that is relatively taller than it is wide.");
        Check(crt[11].All(value => value == 235), "CRT export must show the full picture after the intro.");
        var fadeFrames = await RenderAsync(IntroEffect.FadeIn, 0);
        var middle = Luma(fadeFrames[5], Width / 2, Height / 2);
        Check(fadeFrames[0].All(value => value == 16) && Math.Abs(middle - 125.5) < 3 && fadeFrames[11].All(value => value == 235),
            "Fade export must blend from black to the full picture.");
        var resumed = await RenderAsync(IntroEffect.FadeIn, 0.5);
        Check(Math.Abs(Luma(resumed[0], Width / 2, Height / 2) - 125.5) < 3,
            "A timeline segment starting mid-intro must continue the fade from that point.");
        Console.WriteLine("PASS: intro presets, CRT dark start and vertical-first opening, fade timing, segment offsets, saved defaults and VapourSynth rendering.");
    }

    private static byte Luma(byte[] plane, int x, int y) => plane[y * Width + x];

    private static (int Width, int Height) LitSize(byte[] plane) =>
        (Enumerable.Range(0, Width).Count(x => Luma(plane, x, Height / 2) > 200),
         Enumerable.Range(0, Height).Count(y => Luma(plane, Width / 2, y) > 200));

    // Renders a white 10 fps clip through the intro filter and returns each frame's luma plane.
    private static async Task<List<byte[]>> RenderAsync(IntroEffect effect, double offset)
    {
        var directory = Path.Combine(Path.GetTempPath(), "videoteka-intro-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var script = Path.Combine(directory, "intro.vpy");
            await File.WriteAllTextAsync(script, $$"""
                import vapoursynth as vs
                core = vs.core
                clip = core.std.BlankClip(width={{Width}}, height={{Height}}, format=vs.YUV420P8, length=12, fpsnum=10, fpsden=1, color=[235, 128, 128])
                {{IntroEffects.VapourSynthFilter(effect, 1, offset, 10)}}
                clip.set_output()
                """);
            var info = new ProcessStartInfo(ExportToolPaths.Vspipe)
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
            };
            foreach (var argument in new[] { "-c", "y4m", script, "-" }) info.ArgumentList.Add(argument);
            using var process = Process.Start(info) ?? throw new InvalidOperationException("vspipe could not be started.");
            using var output = new MemoryStream();
            var errors = process.StandardError.ReadToEndAsync();
            await process.StandardOutput.BaseStream.CopyToAsync(output);
            await process.WaitForExitAsync();
            if (process.ExitCode != 0) throw new Exception($"Intro script failed: {await errors}");
            var bytes = output.ToArray();
            var frames = new List<byte[]>();
            var position = Array.IndexOf(bytes, (byte)'\n') + 1;
            var frameSize = Width * Height * 3 / 2;
            while (position < bytes.Length)
            {
                position = Array.IndexOf(bytes, (byte)'\n', position) + 1;
                frames.Add(bytes[position..(position + Width * Height)]);
                position += frameSize;
            }
            Check(frames.Count == 12, "Intro rendering must keep every frame.");
            return frames;
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
