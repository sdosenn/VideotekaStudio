namespace VideotekaStudio.App.Models;

internal static class ScreenshotProcessing
{
    internal static ProjectClip? Resolve(ProjectScreenshot screenshot, IEnumerable<ProjectClip> clips)
    {
        var candidates = clips.Where(clip => clip.HasVideo && clip.Media.Path == screenshot.SourcePath).ToArray();
        bool Contains(ProjectClip clip) => screenshot.PositionSeconds >= clip.SourceIn - 1e-6 && screenshot.PositionSeconds < clip.SourceOut + 1e-6;
        var linked = candidates.FirstOrDefault(clip => clip.Id == screenshot.ClipId);
        if (linked is not null && Contains(linked)) return linked;
        return candidates.FirstOrDefault(Contains) ?? linked ?? candidates.FirstOrDefault();
    }
}
