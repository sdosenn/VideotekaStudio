using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

namespace VideotekaStudio.App;

public partial class MainWindow
{
    private ExportSettings? CurrentScreenshotSettings(ProjectScreenshot screenshot)
    {
        var clip = ScreenshotProcessing.Resolve(screenshot, _clips);
        if (clip is null) return screenshot.Processing;
        var settings = ReadExportSettings();
        settings.Denoise = Hqdn3dService.Effective(clip.Denoise, clip.NoiseProfile);
        settings.NoiseProfile = clip.NoiseProfile;
        settings.Brightness = clip.Brightness;
        settings.Contrast = clip.Contrast;
        settings.Saturation = clip.Saturation;
        settings.Censors = clip.Censors.Count > 0 ? Censors.Clone(clip.Censors) : null;
        // Audio is unrelated to a still image and its noise profile need not be duplicated.
        settings.AudioDenoise = new();
        settings.AudioGainDb = 0;
        settings.AudioShiftMilliseconds = 0;
        return settings;
    }

    private void UpdateScreenshotProcessing(ProjectScreenshot screenshot)
    {
        screenshot.ClipId = ScreenshotProcessing.Resolve(screenshot, _clips)?.Id ?? screenshot.ClipId;
        screenshot.Processing = CurrentScreenshotSettings(screenshot);
    }

    private async Task RefreshProcessedScreenshotsAsync()
    {
        _screenshotCancellation?.Cancel();
        _screenshotCancellation?.Dispose();
        _screenshotCancellation = new CancellationTokenSource();
        _screenshotsBusy = true;
        RefreshScreenshotsUi();
        try
        {
            for (var index = 0; index < _screenshots.Count; index++)
            {
                var screenshot = _screenshots[index];
                UpdateScreenshotProcessing(screenshot);
                var label = $"Screenshot {index + 1}/{_screenshots.Count}";
                ExportStatusText.Text = label + " · applying clip processing…";
                var image = await _screenshotService.CreateThumbnailAsync(screenshot, _screenshotCancellation.Token,
                    new Progress<ExportProgress>(value => ExportStatusText.Text = label + " · " + value.Status + " · " + value.Detail));
                screenshot.Thumbnail?.Dispose();
                screenshot.Thumbnail = image;
            }
        }
        finally { _screenshotsBusy = false; RefreshScreenshotsUi(); }
    }
}
