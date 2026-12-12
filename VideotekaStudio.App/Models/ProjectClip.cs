using Avalonia.Media.Imaging;
using VideotekaStudio.App.Services;

namespace VideotekaStudio.App.Models;

public sealed class ProjectClip(MediaInfo media)
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public MediaInfo Media { get; } = media;
    public double SourceIn { get; set; }
    public double SourceOut { get; set; } = media.DurationSeconds;
    public double AudioIn { get; set; }
    public double AudioOut { get; set; } = media.DurationSeconds;
    public bool HasVideo { get; set; } = true;
    public bool HasAudio { get; set; } = true;
    public bool AudioLinked { get; set; } = true;
    // Audio of a clip with video always sits on A1; audio-only clips can use A1 or A2.
    public int AudioTrack { get => HasVideo ? 1 : _audioTrack; set => _audioTrack = value == 2 ? 2 : 1; }
    private int _audioTrack = 1;
    public int AudioShiftMilliseconds { get; set; }
    public Hqdn3dPreset Denoise { get; set; }
    // Content hash of the measured noise profile (NoiseProfileService); used when Denoise is NoiseProfile.
    public string? NoiseProfile { get; set; }
    public double Brightness { get; set; }
    public double Contrast { get; set; } = 1;
    public double Saturation { get; set; } = 1;
    public IntroEffect Intro { get; set; }
    public double IntroDuration { get; set; } = 1;
    public List<CensorBox> Censors { get; set; } = [];
    public double AudioGainDb { get; set; }
    public AudioDenoiseSettings AudioDenoise { get; set; } = new();
    public AudioAnalysis? AudioAnalysis { get; set; }
    public Bitmap? Thumbnail { get; set; }
    public double TimelineStart { get; set; }
    public double Duration => Math.Max(0.04, SourceOut - SourceIn);
    public string DisplayName => Media.FileName;
}
