using VideotekaStudio.App.Models;

internal static class ClipSettingsChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static void Run()
    {
        MediaInfo Media(string name) => new(name, name, 720, 576, 25, 60, "ffv1", "tt", "PCM");
        var source = new ProjectClip(Media("a.mkv"))
        {
            Brightness = .1, Contrast = 1.2, Saturation = .8, Denoise = Hqdn3dPreset.NoiseProfile, NoiseProfile = "p",
            Intro = IntroEffect.CrtTurnOn, IntroDuration = 2, AudioShiftMilliseconds = 40, AudioGainDb = 3,
            AudioDenoise = new() { Enabled = true, ReductionDb = 18 },
            Censors = [new CensorBox { Start = 1, End = 2 }]
        };
        var other = new ProjectClip(Media("b.mkv")) { SourceIn = 5, SourceOut = 9 };
        var music = new ProjectClip(Media("song.flac")) { HasVideo = false, AudioTrack = 2 };
        var tapeAudio = new ProjectClip(Media("c.mkv")) { HasVideo = false, AudioTrack = 1 };
        var changed = ClipSettings.ApplyToAll(source, [source, other, music, tapeAudio]);
        Check(changed == 2, $"Two other clips share video or the A1 track, {changed} changed.");
        Check(other is { Brightness: .1, Contrast: 1.2, Saturation: .8, Denoise: Hqdn3dPreset.NoiseProfile, NoiseProfile: "p",
                  Intro: IntroEffect.CrtTurnOn, IntroDuration: 2, AudioShiftMilliseconds: 40, AudioGainDb: 3,
                  AudioDenoise.ReductionDb: 18, SourceIn: 5, SourceOut: 9, Censors.Count: 0 },
            "Every clip setting must be copied, but not the trims or censor boxes.");
        Check(tapeAudio is { AudioGainDb: 3, AudioShiftMilliseconds: 40, Brightness: 0 } && music is { AudioGainDb: 0, AudioShiftMilliseconds: 0 },
            "Audio settings go to clips on the same audio track only.");
        Console.WriteLine("PASS: Apply all settings copies every clip setting to the other clips.");
        // Thumbnail splits: equal by default, moved within the neighbours and edges, reset when the image count changes.
        Check(ThumbnailLayout.Splits(null, 3) is [var a, var b] && Math.Abs(a - 1 / 3d) < 1e-9 && Math.Abs(b - 2 / 3d) < 1e-9 &&
              ThumbnailLayout.MoveSplit(null, 3, 0, .9) is [var c, var d] && Math.Abs(c - (2 / 3d - ThumbnailLayout.MinimumGap)) < 1e-9 && d == b &&
              ThumbnailLayout.MoveSplit([.5], 2, 0, -1) is [ThumbnailLayout.MinimumGap] &&
              ThumbnailLayout.Splits([.7], 3) is [var e, _] && Math.Abs(e - 1 / 3d) < 1e-9 &&
              Math.Abs(ThumbnailLayout.DividerCenterX(0, 2, 1920, 1080, [.75]) - 1440) < 1e-9,
            "Thumbnail splits must move between their neighbours and fall back to equal parts.");
        Console.WriteLine("PASS: Thumbnail split positions.");
    }
}
