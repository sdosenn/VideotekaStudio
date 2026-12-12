using Avalonia.Media.Imaging;

namespace VideotekaStudio.App.Models;

public sealed class RecentProject
{
    public string Path { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public DateTimeOffset LastUsedUtc { get; set; }
}

public sealed class RecentProjectCard
{
    public required string Path { get; init; }
    public required string Name { get; init; }
    public Bitmap? Preview { get; init; }
    public bool IsAvailable { get; init; }
    public bool IsMissing => !IsAvailable;
    public bool HasNoPreview => Preview is null;
}
