using Avalonia.Media.Imaging;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

namespace VideotekaStudio.App;

public partial class MainWindow
{
    private readonly ThumbnailPreferencesService _thumbnailPreferencesService = new();
    private ThumbnailPreferences? _thumbnailPreferences;

    private void SaveThumbnailPreferences()
    {
        ScheduleEditCheckpoint();
        _thumbnailPreferences = new ThumbnailPreferences
        {
            Watermark = _watermark,
            DividerPath = _thumbnailDividerPath,
            DividerScale = _thumbnailDividerScale,
            WatermarkLayout = new ThumbnailWatermarkLayout
            {
                Enabled = _thumbnailWatermarkEnabled,
                HeightScale = _thumbnailWatermarkHeightScale,
                CropLeft = _thumbnailWatermarkCropLeft,
                CropRight = _thumbnailWatermarkCropRight,
                CropTop = _thumbnailWatermarkCropTop,
                CropBottom = _thumbnailWatermarkCropBottom,
                VerticalOffset = _thumbnailWatermarkVerticalOffset
            }
        };
        try
        {
            _thumbnailPreferencesService.Save(_thumbnailPreferences);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ExportStatusText.Text = $"Thumbnail preferences could not be saved: {exception.Message}";
        }
    }

    private void ApplyThumbnailPreferences()
    {
        if (_thumbnailPreferences is not { } preferences) return;
        _thumbnailDividerPath = preferences.DividerPath;
        _thumbnailDividerScale = Math.Clamp(preferences.DividerScale, 0.5, 1.5);
        var layout = preferences.WatermarkLayout ?? new();
        _thumbnailWatermarkEnabled = layout.Enabled;
        _thumbnailWatermarkHeightScale = Math.Clamp(layout.HeightScale, 0.5, 1.5);
        _thumbnailWatermarkCropLeft = Math.Clamp(layout.CropLeft, 0, 0.45);
        _thumbnailWatermarkCropRight = Math.Clamp(layout.CropRight, 0, 0.45);
        _thumbnailWatermarkCropTop = Math.Clamp(layout.CropTop, 0, 0.45);
        _thumbnailWatermarkCropBottom = Math.Clamp(layout.CropBottom, 0, 0.45);
        _thumbnailWatermarkVerticalOffset = Math.Clamp(layout.VerticalOffset, -0.5, 0.5);
        if (preferences.Watermark is { } watermark && File.Exists(watermark.ImagePath))
        {
            try
            {
                var image = new Bitmap(watermark.ImagePath);
                ReleaseWatermarkImage();
                _watermark = new WatermarkSettings
                {
                    ImagePath = watermark.ImagePath,
                    Image = image,
                    PixelWidth = image.PixelSize.Width,
                    PixelHeight = image.PixelSize.Height,
                    CenterX = Math.Clamp(watermark.CenterX, -1, 2),
                    CenterY = Math.Clamp(watermark.CenterY, -1, 2),
                    Width = Math.Clamp(watermark.Width, 0.02, 2),
                    RotationDegrees = watermark.RotationDegrees
                };
            }
            catch (Exception exception)
            {
                ExportStatusText.Text = $"Saved watermark could not be loaded: {exception.Message}";
            }
        }
        RebuildTimeline();
        RefreshWatermarkPreview();
    }
}
