using System.Text.Json.Serialization;
using Avalonia.Media.Imaging;

namespace VideotekaStudio.App.Models;

public sealed class WatermarkSettings
{
    public string ImagePath { get; set; } = string.Empty;
    public double CenterX { get; set; } = 0.5;
    public double CenterY { get; set; } = 0.5;
    public double Width { get; set; } = 0.3;
    public double RotationDegrees { get; set; }
    public int PixelWidth { get; set; }
    public int PixelHeight { get; set; }

    [JsonIgnore]
    public Bitmap? Image { get; set; }
}
