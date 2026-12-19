namespace VideotekaStudio.App.Models;

public sealed class ProjectDocument
{
    public int Version { get; set; } = 25;
    public string Name { get; set; } = "Untitled Project";
    public DateTimeOffset SavedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public List<string> MediaPoolPaths { get; set; } = [];
    public List<ProjectClipState> TimelineClips { get; set; } = [];
    // Measured noise profiles by content hash, for the same reason.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? NoiseProfiles { get; set; }
    public int SelectedClipIndex { get; set; } = -1;
    public double PlayheadPosition { get; set; }
    public double TimelineViewStart { get; set; }
    public double TimelineViewDuration { get; set; }
    public ExportSettings ExportSettings { get; set; } = new();
    public double CaptureInputGainDb { get; set; } = -12;
    public bool MuteA1 { get; set; }
    public bool MuteA2 { get; set; }
    public WatermarkSettings? Watermark { get; set; }
    public ProjectFrameSettings? OutputFrame { get; set; }
    public List<ProjectScreenshot> Screenshots { get; set; } = [];
    public string ThumbnailDividerPath { get; set; } = string.Empty;
    public double ThumbnailDividerScale { get; set; } = 1;
    // Thumbnail split positions as fractions of the width; null = equal parts.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double[]? ThumbnailSplits { get; set; }
    public bool ThumbnailWatermarkEnabled { get; set; } = true;
    public double ThumbnailWatermarkHeightScale { get; set; } = 1;
    public double ThumbnailWatermarkCropLeft { get; set; }
    public double ThumbnailWatermarkCropRight { get; set; }
    public double ThumbnailWatermarkCropTop { get; set; }
    public double ThumbnailWatermarkCropBottom { get; set; }
    public double ThumbnailWatermarkVerticalOffset { get; set; }
}

public sealed class ProjectFrameSettings
{
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; } = 1;
    public double Height { get; set; } = 1;
}

public sealed class ProjectClipState
{
    public Guid Id { get; set; }
    public string SourcePath { get; set; } = string.Empty;
    public double TimelineStart { get; set; }
    public double SourceIn { get; set; }
    public double SourceOut { get; set; }
    public double AudioIn { get; set; }
    public double AudioOut { get; set; }
    public bool HasVideo { get; set; } = true;
    public bool HasAudio { get; set; } = true;
    public bool AudioLinked { get; set; } = true;
    public int AudioTrack { get; set; } = 1;
    public int AudioShiftMilliseconds { get; set; }
    public Hqdn3dPreset Denoise { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? NoiseProfile { get; set; }
    public double Brightness { get; set; }
    public double Contrast { get; set; } = 1;
    public double Saturation { get; set; } = 1;
    public IntroEffect Intro { get; set; }
    public double IntroDuration { get; set; } = 1;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<CensorBox>? Censors { get; set; }
    public double AudioGainDb { get; set; }
    public AudioDenoiseSettings AudioDenoise { get; set; } = new();
    // Read legacy per-clip frames only when migrating projects without OutputFrame.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double? CropLeft { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double? CropTop { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double? CropWidth { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double? CropHeight { get; set; }
}
