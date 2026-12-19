using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

public sealed class RecentProjectsService
{
    public const int MaximumProjects = 12;
    private readonly string _directory;
    private string ListPath => Path.Combine(_directory, "recent-projects.json");

    public RecentProjectsService(string? directory = null) => _directory = directory ?? AppDataPaths.Config;

    public List<RecentProject> Load()
    {
        try
        {
            if (!File.Exists(ListPath)) return [];
            var projects = JsonSerializer.Deserialize<List<RecentProject>>(File.ReadAllText(ListPath)) ?? [];
            return projects.OfType<RecentProject>().Where(project => !string.IsNullOrWhiteSpace(project.Path))
                .OrderByDescending(project => project.LastUsedUtc)
                .DistinctBy(project => project.Path, StringComparer.Ordinal)
                .Take(MaximumProjects).ToList();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            System.Diagnostics.Debug.WriteLine($"Recent projects could not be loaded: {exception.Message}");
            return [];
        }
    }

    public void Record(string path, string name)
    {
        path = Path.GetFullPath(path);
        var projects = Load();
        projects.RemoveAll(project => string.Equals(project.Path, path, StringComparison.Ordinal));
        projects.Insert(0, new RecentProject
        {
            Path = path,
            Name = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(path) : name,
            LastUsedUtc = DateTimeOffset.UtcNow
        });
        Save(projects.Take(MaximumProjects));
    }

    public bool Remove(string path)
    {
        path = Path.GetFullPath(path);
        var projects = Load();
        if (projects.RemoveAll(project => string.Equals(project.Path, path, StringComparison.Ordinal)) == 0) return false;
        Save(projects);
        // Only the recent entry and its cached image are removed, never the project itself.
        try { ClearPreview(path); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"Removed recent project; preview cleanup failed: {exception.Message}");
        }
        return true;
    }

    private void Save(IEnumerable<RecentProject> projects)
    {
        Directory.CreateDirectory(_directory);
        var temporaryPath = ListPath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(projects,
            new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporaryPath, ListPath, overwrite: true);
    }

    public string PreviewPath(string projectPath)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(projectPath))));
        return Path.Combine(_directory, "project-previews", key + ".png");
    }

    public void SavePreview(string projectPath, byte[] png)
    {
        var path = PreviewPath(projectPath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = path + ".tmp";
        File.WriteAllBytes(temporaryPath, png);
        File.Move(temporaryPath, path, overwrite: true);
    }

    // File.Delete ignores a missing file but not a missing folder (no preview was ever saved).
    public void ClearPreview(string projectPath)
    {
        var path = PreviewPath(projectPath);
        if (File.Exists(path)) File.Delete(path);
    }
}
