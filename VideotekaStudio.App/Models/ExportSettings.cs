namespace VideotekaStudio.App.Models;

public sealed class ExportSettings
{
    public bool EnableDeinterlace { get; set; }
    public bool EnableWatermark { get; set; } = true;
    [System.Text.Json.Serialization.JsonIgnore]
    public int FrameRateMultiplier => EnableDeinterlace ? 2 : 1;
    public string QtgmcPreset { get; set; } = "Medium";
    public int SourceMatch { get; set; } = 2;
    public double QtgmcSharpness { get; set; } = 0.15;
    public bool EnableQtgmcGpu { get; set; }
    public int QtgmcGpuDeviceIndex { get; set; }
    // The export GPU by name (Export › GPU): encoder, Vulkan interpolation, UVR and live capture use it.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? GpuName { get; set; }
    public int OutputWidth { get; set; } = 1440;
    public int OutputHeight { get; set; } = 1080;
    public bool EnableFineSharp { get; set; } = true;
    public double FineSharpStrength { get; set; } = 2.5;
    public double FineSharpEqualization { get; set; } = 1.0;
    public bool FineSharpBeforeUpscale { get; set; }
    public string VideoCodec { get; set; } = "hevc";
    public int? CqpQuality { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? QpI { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? QpP { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? QpB { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public int EffectiveCqpQuality => CqpQuality ?? QpP ?? 23;
    public int AudioShiftMilliseconds { get; set; }
    public Hqdn3dPreset Denoise { get; set; }
    // Content hash of the measured noise profile (NoiseProfileService); used when Denoise is NoiseProfile.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? NoiseProfile { get; set; }
    public double Brightness { get; set; }
    public double Contrast { get; set; } = 1;
    public double Saturation { get; set; } = 1;
    public IntroEffect Intro { get; set; }
    public double IntroDuration { get; set; } = 1;
    // Seconds of the clip already elapsed at the first exported frame (timeline segments start mid-clip).
    [System.Text.Json.Serialization.JsonIgnore]
    public double IntroOffset { get; set; }
    // The clip's censor boxes (source seconds); set per clip for export and screenshots.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<CensorBox>? Censors { get; set; }
    public double AudioGainDb { get; set; }
    public AudioDenoiseSettings AudioDenoise { get; set; } = new();
    public double CropLeft { get; set; }
    public double CropTop { get; set; }
    public double CropWidth { get; set; } = 1;
    public double CropHeight { get; set; } = 1;
    public string EncoderQuality { get; set; } = "high";
    public string VspipePath { get; set; } = ExportToolPaths.Vspipe;
    public string QsvEncPath { get; set; } = ExportToolPaths.QsvEnc;
    public string ExtraPluginPath { get; set; } = ExportToolPaths.Plugins;
    public string PythonModulePath { get; set; } = ExportToolPaths.PythonModules;
}
