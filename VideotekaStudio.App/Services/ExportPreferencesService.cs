using System.Text.Json;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

public sealed class ExportPreferencesService
{
    private readonly string _path;
    private readonly bool _seedRecent;
    public ExportPreferencesService(string? path = null)
    {
        _seedRecent = path is null;
        _path = path ?? Path.Combine(AppDataPaths.Config, "export.json");
    }

    public ExportSettings Load()
    {
        try
        {
            if (File.Exists(_path)) return ForNewProject(JsonSerializer.Deserialize<ExportSettings>(File.ReadAllText(_path)) ?? new());
            // First launch after upgrading starts from the last saved project.
            if (_seedRecent && new RecentProjectsService().Load().FirstOrDefault(p => File.Exists(p.Path)) is { } recent &&
                JsonSerializer.Deserialize<ProjectDocument>(File.ReadAllText(recent.Path)) is { } project)
            {
                if (project.Version < 14) project.ExportSettings.EnableDeinterlace = true;
                return ForNewProject(project.ExportSettings);
            }
            return new ExportSettings();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            System.Diagnostics.Debug.WriteLine(e.Message);
            return new();
        }
    }

    public void Save(ExportSettings settings)
    {
        var json = JsonSerializer.Serialize(ForNewProject(settings), new JsonSerializerOptions { WriteIndented = true });
        if (File.Exists(_path) && File.ReadAllText(_path) == json) return;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        File.WriteAllText(_path + ".tmp", json);
        File.Move(_path + ".tmp", _path, true);
    }

    internal static ExportSettings ForNewProject(ExportSettings settings)
    {
        var copy = JsonSerializer.Deserialize<ExportSettings>(JsonSerializer.Serialize(settings))!;
        // The export controls carry over; another project's framing and clip effects do not.
        copy.CropLeft = copy.CropTop = 0; copy.CropWidth = copy.CropHeight = 1;
        copy.Brightness = copy.AudioGainDb = 0; copy.Contrast = copy.Saturation = 1;
        copy.AudioShiftMilliseconds = 0; copy.AudioDenoise = new(); copy.Denoise = Hqdn3dPreset.Off;
        copy.Intro = IntroEffect.None; copy.IntroDuration = 1;
        return copy;
    }
}
