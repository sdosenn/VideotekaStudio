using System.Text.Json;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

public sealed class ThumbnailPreferences
{
    public WatermarkSettings? Watermark { get; set; }
    public string DividerPath { get; set; } = string.Empty;
    public double DividerScale { get; set; } = 1;
    public ThumbnailWatermarkLayout WatermarkLayout { get; set; } = new();
}

public sealed class ThumbnailPreferencesService
{
    private readonly string _filePath;

    public ThumbnailPreferencesService(string? filePath = null) => _filePath = filePath ?? Path.Combine(AppDataPaths.Config, "thumbnail.json");

    public ThumbnailPreferences? Load()
    {
        try
        {
            return File.Exists(_filePath)
                ? JsonSerializer.Deserialize<ThumbnailPreferences>(File.ReadAllText(_filePath))
                : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            System.Diagnostics.Debug.WriteLine($"Thumbnail preferences could not be loaded: {exception.Message}");
            return null;
        }
    }

    public void Save(ThumbnailPreferences preferences)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
        var temporaryPath = _filePath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(preferences,
            new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporaryPath, _filePath, overwrite: true);
    }
}
