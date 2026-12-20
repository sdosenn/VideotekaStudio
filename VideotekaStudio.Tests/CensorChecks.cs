using System.Diagnostics;
using System.Text.Json;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

internal static class CensorChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static async Task RunAsync()
    {
        // Preview: a 40x30 frame of irregular detail, box over the right half from 2 s to 4 s.
        const int width = 40, height = 30;
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var i = (y * width + x) * 4;
            pixels[i] = pixels[i + 1] = pixels[i + 2] = (byte)((x * 37 + y * 91 + x * y * 13) % 256); pixels[i + 3] = 255;
        }
        var box = new CensorBox { Left = .5, Top = 0, Width = .5, Height = 1, Start = 2, End = 4 };
        Check(ReferenceEquals(Censors.ApplyBgra(pixels, width, height, [box], 1.99), pixels) &&
              ReferenceEquals(Censors.ApplyBgra(pixels, width, height, [box], 4), pixels),
            "A censor box must hide nothing outside its time range (the end frame is no longer hidden).");
        foreach (var style in Enum.GetValues<CensorStyle>())
        {
            box.Style = style;
            var hidden = Censors.ApplyBgra(pixels, width, height, [box], 3);
            var left = Enumerable.Range(0, height).All(y => hidden.AsSpan((y * width) * 4, width / 2 * 4).SequenceEqual(pixels.AsSpan((y * width) * 4, width / 2 * 4)));
            var right = Enumerable.Range(0, height).Sum(y => Enumerable.Range(width / 2, width / 2).Count(x => hidden[(y * width + x) * 4] != pixels[(y * width + x) * 4]));
            Check(left && right > width * height / 4, $"{style} must change the box and nothing else.");
            if (style == CensorStyle.Black)
                Check(Enumerable.Range(width / 2, width / 2).All(x => hidden[(5 * width + x) * 4 + 2] == 0), "Black box must be black.");
        }
        // A box large enough for the text: white letters in its middle, none when the text is switched off.
        var large = new byte[400 * 300 * 4];
        int White(bool text) => Censors.ApplyBgra(large, 400, 300,
            [new CensorBox { Left = 0, Top = 0, Width = 1, Height = 1, End = 1, Style = CensorStyle.Black, ShowText = text }], 0)
            .Where((value, index) => index % 4 == 2 && value == 255).Count();
        Check(White(true) > 2000 && White(false) == 0, "A censor box must say CENSORED unless the text is off.");
        var odd = Censors.Normalize(new CensorBox { Left = .9, Top = -1, Width = .5, Height = double.NaN, Start = 5, End = 1, Style = (CensorStyle)9 });
        Check(odd is { Left: .5, Top: 0, Width: .5, Height: .3, Start: 5, End: 5, Style: CensorStyle.Pixelate }, "Censor boxes must be kept inside the picture.");

        var saved = JsonSerializer.Deserialize<ProjectDocument>(JsonSerializer.Serialize(new ProjectDocument
        {
            TimelineClips = [new() { SourcePath = "a.mkv", Censors = [new CensorBox { Left = .1, Start = 3, End = 7, Style = CensorStyle.Blur }] }]
        }))!;
        Check(saved is { Version: 25 } && saved.TimelineClips[0].Censors is [{ Left: .1, Start: 3, End: 7, Style: CensorStyle.Blur }],
            "Censor boxes must be saved with the project.");
        Check(Censors.VapourSynthFilter([], 0, 25, 720, 576) == "" &&
              Censors.VapourSynthFilter([new CensorBox { Start = 1, End = 2 }], 3, 25, 720, 576) == "",
            "A segment that does not reach a censor box needs no filter.");

        await RenderAsync();
        Console.WriteLine("PASS: Censor boxes: preview pixels, time range, project save and VapourSynth render of pixelate, blur and black.");
    }

    // The export filter on a real 10-bit 4:2:2 clip: frames 3–5 hidden inside the box only, other frames untouched.
    private static async Task RenderAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"videoteka-censor-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var source = Path.Combine(directory, "source.mkv");
            await RunAsync(VideotekaStudio.App.Models.ExportToolPaths.Ffmpeg, null, "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=720x576:rate=25:duration=0.4",
                "-vf", "format=yuv422p10le", "-c:v", "ffv1", "-level", "3", source);
            var script = new System.Text.StringBuilder($$"""
                import vapoursynth as vs
                import numpy as np
                core = vs.core
                source = core.bs.VideoSource(source={{JsonSerializer.Serialize(source)}}, cachemode=0)

                """);
            foreach (var style in Enum.GetValues<CensorStyle>())
            {
                // Source seconds 1.12–1.24 with the clip starting at 1.0 s: frames 3, 4 and 5.
                var box = new CensorBox { Left = .25, Top = .25, Width = .5, Height = .5, Start = 1.12, End = 1.24, Style = style };
                script.AppendLine("clip = source");
                script.AppendLine(Censors.VapourSynthFilter([box], 1.0, 25, 720, 576));
                script.AppendLine($$"""
                    def differs(a, b, x, y, w, h):
                        import numpy as np
                        fa, fb = a.get_frame(0), b.get_frame(0)
                        return [bool((np.asarray(fa[p])[y:y + h, x >> (p and 1):(x + w) >> (p and 1)] != np.asarray(fb[p])[y:y + h, x >> (p and 1):(x + w) >> (p and 1)]).any()) for p in range(3)]
                    assert clip.num_frames == source.num_frames and clip.format.id == source.format.id
                    for n in range(source.num_frames):
                        inside = differs(clip[n], source[n], 180, 144, 360, 288)
                        outside = (differs(clip[n], source[n], 0, 0, 720, 144) + differs(clip[n], source[n], 0, 432, 720, 144) +
                                   differs(clip[n], source[n], 0, 144, 180, 288) + differs(clip[n], source[n], 540, 144, 180, 288))
                        assert not any(outside), ({{(int)style}}, n, "outside")
                        assert any(inside) == (3 <= n <= 5), ({{(int)style}}, n, inside)
                        if {{(int)style}} == 2 and n == 4:
                            luma = np.asarray(clip.get_frame(n)[0])[144:432, 180:540]
                            assert (luma == 64).mean() > .7 and (luma == 940).sum() > 3000, "black box with CENSORED text"
                    """);
            }
            script.AppendLine("print('ok')");
            var path = Path.Combine(directory, "check.py");
            await File.WriteAllTextAsync(path, script.ToString());
            var output = await RunAsync(ExportToolPaths.Python, new() { ["VAPOURSYNTH_EXTRA_PLUGIN_PATH"] = ExportToolPaths.Plugins }, path);
            Check(output.Trim().EndsWith("ok"), $"The censor filter must hide only frames 3–5 inside the box: {output}");

            // The whole still/export script, deinterlaced to double rate: the box lands on the right source seconds.
            var interlaced = Path.Combine(directory, "interlaced.mkv");
            await RunAsync(VideotekaStudio.App.Models.ExportToolPaths.Ffmpeg, null, "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=720x576:rate=25:duration=1",
                "-vf", "format=yuv422p10le,setfield=tff", "-c:v", "ffv1", "-level", "3", interlaced);
            var media = await new FfprobeService().ProbeAsync(interlaced);
            var settings = new ExportSettings { OutputWidth = 720, OutputHeight = 576, EnableFineSharp = false,
                EnableDeinterlace = true, QtgmcPreset = "Fast", SourceMatch = 0 };
            async Task<byte[]> Still(double position, bool censored)
            {
                settings.Censors = censored ? [new CensorBox { Left = .25, Top = .25, Width = .5, Height = .5, Start = .2, End = .6 }] : null;
                var png = Path.Combine(directory, $"still-{position}-{censored}.png");
                await new ExportService().RenderStillAsync(media, position, settings, png, CancellationToken.None);
                await RunAsync(VideotekaStudio.App.Models.ExportToolPaths.Ffmpeg, null, "-v", "error", "-y", "-i", png, "-pix_fmt", "gray", "-frames:v", "1", "-f", "rawvideo", png + ".gray");
                return await File.ReadAllBytesAsync(png + ".gray");
            }
            int Changed(byte[] a, byte[] b, int x0, int y0, int x1, int y1) =>
                Enumerable.Range(y0, y1 - y0).Sum(y => Enumerable.Range(x0, x1 - x0).Count(x => a[y * 720 + x] != b[y * 720 + x]));
            var before = await Still(.12, censored: false);
            var hiddenBefore = await Still(.12, censored: true);
            var during = await Still(.32, censored: false);
            var hiddenDuring = await Still(.32, censored: true);
            Check(before.Length == 720 * 576 && Changed(before, hiddenBefore, 0, 0, 720, 576) == 0,
                "A still before the box's start must not be censored.");
            Check(Changed(during, hiddenDuring, 200, 160, 520, 416) > 10000 && Changed(during, hiddenDuring, 0, 0, 720, 120) == 0,
                "A still inside the box's time range must be censored inside the box only.");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static async Task<string> RunAsync(string program, Dictionary<string, string>? environment, params string[] arguments)
    {
        var info = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        foreach (var (key, value) in environment ?? []) info.Environment[key] = value;
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new Exception($"{program}: {await errors}");
        return await output;
    }
}
