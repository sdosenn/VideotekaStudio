using Avalonia;
using VideotekaStudio.App.Controls;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

internal static class FrameAndLevelChecks
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    public static async Task RunAsync()
    {
        var screen = new Rect(50, 40, 500, 300);
        Check(FrameOverlay.HitTestFrame(new Point(76, 66), screen) == FrameOverlay.DragMode.TopLeft &&
              FrameOverlay.HitTestFrame(new Point(524, 314), screen) == FrameOverlay.DragMode.BottomRight,
            "Enlarged corner targets must take priority over edge and move targets.");
        foreach (var (point, mode) in new[] {
            (new Point(67, 190), FrameOverlay.DragMode.Left), (new Point(545, 190), FrameOverlay.DragMode.Right),
            (new Point(300, 45), FrameOverlay.DragMode.Top), (new Point(300, 335), FrameOverlay.DragMode.Bottom) })
            Check(FrameOverlay.HitTestFrame(point, screen) == mode, "Each edge must select its own resize direction.");
        Check(FrameOverlay.HitTestFrame(screen.Center, screen) == FrameOverlay.DragMode.Move &&
              FrameOverlay.HitTestFrame(new Point(0, 0), screen) == FrameOverlay.DragMode.None, "Interior moves; distant points do not drag.");
        var frame = new Rect(.2, .2, .6, .6);
        foreach (var mode in new[] { FrameOverlay.DragMode.Left, FrameOverlay.DragMode.Right })
        {
            var resized = FrameOverlay.ResizeFrame(frame, mode, .1, .15);
            Check(Math.Abs(resized.Top - frame.Top) < 1e-9 && Math.Abs(resized.Height - frame.Height) < 1e-9,
                "Dragging a vertical edge must preserve vertical framing.");
            Check(Math.Abs((mode == FrameOverlay.DragMode.Left ? resized.Right - frame.Right : resized.Left - frame.Left)) < 1e-9,
                "Horizontal resizing must anchor the opposite edge.");
        }
        foreach (var mode in new[] { FrameOverlay.DragMode.Top, FrameOverlay.DragMode.Bottom })
        {
            var resized = FrameOverlay.ResizeFrame(frame, mode, .1, .15);
            Check(Math.Abs(resized.Left - frame.Left) < 1e-9 && Math.Abs(resized.Width - frame.Width) < 1e-9,
                "Dragging a horizontal edge must preserve horizontal framing.");
            Check(Math.Abs((mode == FrameOverlay.DragMode.Top ? resized.Bottom - frame.Bottom : resized.Top - frame.Top)) < 1e-9,
                "Vertical resizing must anchor the opposite edge.");
        }
        foreach (var mode in Enum.GetValues<FrameOverlay.DragMode>())
        foreach (var delta in new[] { -5d, 5d })
        {
            var resized = FrameOverlay.ResizeFrame(frame, mode, delta, delta);
            Check(resized.Left >= 0 && resized.Top >= 0 && resized.Right <= 1.000001 && resized.Bottom <= 1.000001 &&
                  resized.Width >= .049999 && resized.Height >= .049999, "Dragging beyond bounds must retain a valid non-inverted frame.");
        }
        Console.WriteLine("PASS: larger frame corner targets, four independent edges, anchored resize, minimum size and bounds.");

        var directory = Path.Combine(Path.GetTempPath(), "stax-levels-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "tone.f32");
            var samples = new float[48000 * 2];
            for (var i = 0; i < 48000; i++) { samples[i * 2] = (float)(.1 * Math.Sin(2 * Math.PI * 1000 * i / 48000)); samples[i * 2 + 1] = (float)(.25 * Math.Sin(2 * Math.PI * 1000 * i / 48000)); }
            var bytes = new byte[samples.Length * 4]; Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
            // WAV float format allows FFmpeg to infer the input without analysis-specific options.
            var wav = Path.Combine(directory, "tone.wav");
            using (var writer = new BinaryWriter(File.Create(wav)))
            {
                writer.Write("RIFF"u8); writer.Write(36 + bytes.Length); writer.Write("WAVEfmt "u8); writer.Write(16);
                writer.Write((short)3); writer.Write((short)2); writer.Write(48000); writer.Write(48000 * 8); writer.Write((short)8); writer.Write((short)32);
                writer.Write("data"u8); writer.Write(bytes.Length); writer.Write(bytes);
            }
            var analysis = await new AudioWaveformService().BuildAsync(wav, 1, 100);
            Check(Math.Abs(analysis.LeftLevels.Max() - .1) < .001 && Math.Abs(analysis.RightLevels.Max() - .25) < .001 && analysis.Waveform.Max() > .99,
                "Meters must retain absolute stereo amplitudes while the waveform remains normalized.");
            Check(Math.Abs(AudioLevelMeter.Decibels(.1) + 20) < 1e-6 && Math.Abs(AudioLevelMeter.Position(.1) - 2d / 3) < 1e-6,
                "Meter must map actual amplitudes to a logarithmic dBFS scale.");
            Check(AudioLevelMeter.Color(.25) == "#65C984" && AudioLevelMeter.Color(.8) == "#E7BC57" && AudioLevelMeter.Color(1) == "#E45B55" &&
                  AudioLevelMeter.Color(.25 * Math.Pow(10, 13d / 20)) == "#E45B55", "Only clipping peaks including clip gain turn red.");
            var media = new MediaInfo(wav, "Test clip", 720, 576, 25, 10, "ffv1", "tt", "pcm");
            var clips = new[] {
                new ProjectClip(media) { HasAudio = false, Brightness = -.03, Contrast = 1.2, Saturation = .4, Denoise = Hqdn3dPreset.RfStrong },
                new ProjectClip(media) { HasVideo = false, AudioGainDb = 11.52, AudioShiftMilliseconds = 75,
                    AudioDenoise = new() { Enabled = true, ReductionDb = 18, Sensitivity = 7, SmoothingBins = 4, NoisePower = new double[2050], ProfileStart = 2, ProfileDuration = 1 } } };
            var description = ExportSettingsDescription.Build(new() { CropLeft = .05, EnableDeinterlace = true }, clips, new() { ImagePath = wav, CenterX = .7, CenterY = .8 });
            foreach (var expected in new[] { "saturation 40%", "contrast 120%", "brightness -3%", "RF Strong", "Test clip (A1)", "gain 11.52 dB", "shift 75 ms", "reduction 18 dB", "sensitivity 7", "smoothing 4 bins", "position 70%, 80%", "Framing: x 5%", "FineSharp:", "SourceMatch" })
                Check(description.Contains(expected), "Copied settings missing: " + expected);
            foreach (var omitted in new[] { wav, "Tools:", "Source trim:", "FFT", "Noise profile:", "BT.601", "hop 512", "xstr", "0.########" })
                Check(!description.Contains(omitted), "Clipboard summary must omit internal detail: " + omitted);
            Check(description.Split('\n').Length <= 18, "Two clips should produce a concise, readable summary.");
            var disabled = ExportSettingsDescription.Build(new() { EnableWatermark = false }, clips, new() { ImagePath = wav });
            Check(disabled.Contains("Deinterlace: Off") && disabled.Contains("25 fps") && disabled.Contains("Watermark: Off"),
                "Copied settings must describe disabled processing and original frame rate.");
            var files = new ProjectFileService();
            var projectPath = Path.Combine(directory, "toggles.srop");
            await files.SaveAsync(projectPath, new() { ExportSettings = new() { EnableWatermark = false, EnableDeinterlace = true } });
            var saved = await files.LoadAsync(projectPath);
            Check(!saved.ExportSettings.EnableWatermark && saved.ExportSettings.EnableDeinterlace,
                "Output switches must survive save/load and history snapshots.");
            var legacyColorSettings = System.Text.Json.JsonSerializer.Deserialize<ExportSettings>("{\"ConvertToBt709\":true}")!;
            Check(!System.Text.Json.JsonSerializer.Serialize(legacyColorSettings).Contains("ConvertToBt709"),
                "Legacy colorspace conversion must be ignored and omitted from new settings.");
            Check(!new ExportSettings().EnableDeinterlace, "New projects must require explicit deinterlace opt-in.");
            await File.WriteAllTextAsync(projectPath, "{\"Version\":13,\"ExportSettings\":{}}");
            Check((await files.LoadAsync(projectPath)).ExportSettings.EnableDeinterlace,
                "Older projects must retain their previous QTGMC processing until explicitly disabled.");
        }
        finally { Directory.Delete(directory, true); }
        Console.WriteLine("PASS: absolute stereo dBFS peaks, clipping threshold, normalized waveform and complete per-clip copied processing settings.");
    }
}
