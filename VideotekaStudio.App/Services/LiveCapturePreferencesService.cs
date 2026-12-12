using System.Diagnostics;
using System.Text.Json;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

public sealed class LiveCapturePreferences
{
    public string? VideoDevicePath { get; set; }
    public string? VideoPixelFormat { get; set; }
    public int VideoWidth { get; set; }
    public int VideoHeight { get; set; }
    public double VideoFps { get; set; }
    public string? AudioSourceName { get; set; }
    public double InputGainDb { get; set; } = -12;
    public bool MonitorAudio { get; set; }
    public LineTbcSettings LineTbc { get; set; } = new();
}

public sealed class LiveCapturePreferencesService
{
    private static readonly string FilePath = Path.Combine(AppDataPaths.Config, "live-capture.json");

    public LiveCapturePreferences Load()
    {
        try
        {
            return File.Exists(FilePath)
                ? JsonSerializer.Deserialize<LiveCapturePreferences>(File.ReadAllText(FilePath)) ?? new()
                : new();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            Debug.WriteLine($"Live capture preferences could not be loaded: {exception.Message}");
            return new();
        }
    }

    public void Save(LiveCapturePreferences preferences)
    {
        var directory = Path.GetDirectoryName(FilePath)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = FilePath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(preferences, new JsonSerializerOptions
        {
            WriteIndented = true
        }));
        File.Move(temporaryPath, FilePath, overwrite: true);
    }
}
