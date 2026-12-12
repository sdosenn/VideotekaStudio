using System.Text.Json;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

public sealed class ProjectFileService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public async Task SaveAsync(string path, ProjectDocument project, CancellationToken cancellationToken = default)
    {
        project.SavedAtUtc = DateTimeOffset.UtcNow;
        var json = JsonSerializer.Serialize(project, JsonOptions);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        var temporaryPath = path + ".tmp";
        await File.WriteAllTextAsync(temporaryPath, json, cancellationToken);
        File.Move(temporaryPath, path, overwrite: true);
    }

    public async Task<ProjectDocument> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = File.OpenRead(path);
        var project = await JsonSerializer.DeserializeAsync<ProjectDocument>(stream, JsonOptions, cancellationToken);
        if (project is null) throw new InvalidDataException("The project file is empty or invalid.");
        if (project.Version > 25) throw new InvalidDataException($"Project version {project.Version} is not supported.");
        if (project.Version < 14)
        {
            // Earlier versions always used QTGMC; retain the saved project's appearance.
            project.ExportSettings.EnableDeinterlace = true;
            foreach (var screenshot in project.Screenshots)
                if (screenshot.Processing is not null) screenshot.Processing.EnableDeinterlace = true;
        }
        return project;
    }
}
