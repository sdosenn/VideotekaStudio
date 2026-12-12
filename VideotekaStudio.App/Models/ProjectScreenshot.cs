using System.Text.Json.Serialization;
using Avalonia.Media.Imaging;

namespace VideotekaStudio.App.Models;

public sealed class ProjectScreenshot
{
    public string SourcePath { get; set; } = string.Empty;
    public double PositionSeconds { get; set; }
    public double OffsetX { get; set; }
    public double OffsetY { get; set; }
    public double Zoom { get; set; } = 1;
    public Guid? ClipId { get; set; }
    public ExportSettings? Processing { get; set; }

    [JsonIgnore]
    public Bitmap? Thumbnail { get; set; }

    [JsonIgnore]
    public int SlotNumber { get; set; }

    [JsonIgnore]
    public string DisplayName => Path.GetFileName(SourcePath);

    [JsonIgnore]
    public string PositionLabel
    {
        get
        {
            var time = TimeSpan.FromSeconds(Math.Max(0, PositionSeconds));
            return $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}.{time.Milliseconds:000}";
        }
    }
}
