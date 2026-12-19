using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

namespace VideotekaStudio.App;

public partial class ThumbnailComposerWindow : Window
{
    private List<ProjectScreenshot> _screenshots = [];
    private ScreenshotService _screenshotService = new();
    private string _projectName = "thumbnail";
    private Bitmap? _dividerImage;
    private CancellationTokenSource? _exportCancellation;
    private bool _loadingControls = true;
    private bool _loadingImageZoom;

    public string DividerPath { get; private set; } = string.Empty;
    public double DividerScale { get; private set; } = 1;
    public double[]? Splits => Composer.Splits;
    public string WatermarkPath { get; private set; } = string.Empty;
    public ThumbnailWatermarkLayout WatermarkLayout { get; private set; } = new();
    public string? LastExportPath { get; private set; }

    public ThumbnailComposerWindow()
    {
        InitializeComponent();
        _loadingControls = false;
        Composer.SelectionChanged += (_, _) => UpdateSelectedLabel();
        Composer.ZoomChanged += (_, _) => UpdateSelectedLabel();
        Closing += (_, _) =>
        {
            _exportCancellation?.Cancel();
            _dividerImage?.Dispose();
        };
    }

    public ThumbnailComposerWindow(List<ProjectScreenshot> screenshots,
        ScreenshotService screenshotService, string projectName, string dividerPath, double dividerScale,
        WatermarkSettings? watermark, ThumbnailWatermarkLayout watermarkLayout, double[]? splits = null) : this()
    {
        Composer.Splits = splits;
        _screenshots = screenshots;
        _screenshotService = screenshotService;
        _projectName = projectName;
        DividerPath = dividerPath;
        DividerScale = Math.Clamp(dividerScale, 0.5, 1.5);
        WatermarkLayout = watermarkLayout.Clone();
        WatermarkPath = watermark is { Image: not null } && File.Exists(watermark.ImagePath)
            ? watermark.ImagePath
            : string.Empty;
        Composer.Screenshots = screenshots;
        Composer.DividerScale = DividerScale;
        Composer.BottomWatermarkImage = string.IsNullOrWhiteSpace(WatermarkPath) ? null : watermark?.Image;
        Composer.BottomWatermarkLayout = WatermarkLayout;
        _loadingControls = true;
        ThumbnailWatermarkEnabled.IsChecked = WatermarkLayout.Enabled;
        DividerSizeSlider.Value = DividerScale;
        WatermarkHeightSlider.Value = WatermarkLayout.HeightScale;
        WatermarkCropLeftSlider.Value = WatermarkLayout.CropLeft;
        WatermarkCropRightSlider.Value = WatermarkLayout.CropRight;
        WatermarkCropTopSlider.Value = WatermarkLayout.CropTop;
        WatermarkCropBottomSlider.Value = WatermarkLayout.CropBottom;
        WatermarkPositionSlider.Value = WatermarkLayout.VerticalOffset;
        _loadingControls = false;
        WatermarkFileText.Text = string.IsNullOrWhiteSpace(WatermarkPath)
            ? "No video watermark loaded"
            : Path.GetFileName(WatermarkPath);
        UpdateWatermarkAvailability();
        UpdateWatermarkControlLabels();
        LoadDividerImage(DividerPath);
        UpdateSelectedLabel();
    }

    private void ResetSplitsButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        Composer.Splits = null;
        Composer.InvalidateVisual();
        ComposerStatusText.Text = "Splits reset to equal parts";
    }

    private void MoveImageLeftButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        MoveSelectedImage(-1);

    private void MoveImageRightButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        MoveSelectedImage(1);

    private void MoveSelectedImage(int direction)
    {
        var source = Composer.SelectedIndex;
        var target = source + direction;
        if (source < 0 || target < 0 || target >= _screenshots.Count) return;
        (_screenshots[source], _screenshots[target]) = (_screenshots[target], _screenshots[source]);
        Composer.SelectImage(target);
        ComposerStatusText.Text = $"Image moved to position {target + 1}";
    }

    private async void ChooseDividerButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose divider image",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Image") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp"] },
                FilePickerFileTypes.All
            ]
        });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path)) LoadDividerImage(path);
    }

    private void ClearDividerButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        DividerPath = string.Empty;
        _dividerImage?.Dispose();
        _dividerImage = null;
        Composer.DividerImage = null;
        Composer.InvalidateVisual();
        DividerFileText.Text = "No divider image";
    }

    private void DividerSizeSlider_OnValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_loadingControls) return;
        DividerScale = e.NewValue;
        if (Composer is null) return;
        Composer.DividerScale = DividerScale;
        Composer.InvalidateVisual();
    }

    private void ThumbnailWatermarkEnabled_OnChanged(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_loadingControls || Composer is null || ThumbnailWatermarkEnabled is null) return;
        WatermarkLayout.Enabled = ThumbnailWatermarkEnabled.IsChecked == true;
        UpdateWatermarkAvailability();
        Composer.InvalidateVisual();
    }

    private void UpdateWatermarkAvailability()
    {
        var hasWatermark = !string.IsNullOrWhiteSpace(WatermarkPath);
        ThumbnailWatermarkEnabled.IsEnabled = hasWatermark && ExportPngButton.IsEnabled;
        var enabled = hasWatermark && WatermarkLayout.Enabled;
        WatermarkHeightSlider.IsEnabled = enabled;
        WatermarkCropLeftSlider.IsEnabled = enabled;
        WatermarkCropRightSlider.IsEnabled = enabled;
        WatermarkCropTopSlider.IsEnabled = enabled;
        WatermarkCropBottomSlider.IsEnabled = enabled;
        WatermarkPositionSlider.IsEnabled = enabled;
        ResetWatermarkButton.IsEnabled = enabled;
    }

    private void WatermarkHeightSlider_OnValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        UpdateWatermarkLayoutFromControls();
    }

    private void WatermarkLayoutSlider_OnValueChanged(object? sender, RangeBaseValueChangedEventArgs e) =>
        UpdateWatermarkLayoutFromControls();

    private void UpdateWatermarkLayoutFromControls()
    {
        if (_loadingControls) return;
        if (Composer is null || WatermarkHeightSlider is null || WatermarkCropLeftSlider is null ||
            WatermarkCropRightSlider is null || WatermarkCropTopSlider is null ||
            WatermarkCropBottomSlider is null || WatermarkPositionSlider is null) return;
        WatermarkLayout.HeightScale = WatermarkHeightSlider.Value;
        WatermarkLayout.CropLeft = WatermarkCropLeftSlider.Value;
        WatermarkLayout.CropRight = WatermarkCropRightSlider.Value;
        WatermarkLayout.CropTop = WatermarkCropTopSlider.Value;
        WatermarkLayout.CropBottom = WatermarkCropBottomSlider.Value;
        WatermarkLayout.VerticalOffset = WatermarkPositionSlider.Value;
        UpdateWatermarkControlLabels();
        Composer.InvalidateVisual();
    }

    private void UpdateWatermarkControlLabels()
    {
        if (WatermarkCropLeftText is null || WatermarkPositionText is null) return;
        WatermarkCropLeftText.Text = $"Left {WatermarkLayout.CropLeft:P0}";
        WatermarkCropRightText.Text = $"Right {WatermarkLayout.CropRight:P0}";
        WatermarkCropTopText.Text = $"Top {WatermarkLayout.CropTop:P0}";
        WatermarkCropBottomText.Text = $"Bottom {WatermarkLayout.CropBottom:P0}";
        var position = WatermarkLayout.VerticalOffset;
        WatermarkPositionText.Text = position == 0 ? "Position 0%" :
            position > 0 ? $"Up {position:P0}" : $"Down {-position:P0}";
    }

    private void ResetWatermarkButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        WatermarkHeightSlider.Value = 1;
        WatermarkCropLeftSlider.Value = 0;
        WatermarkCropRightSlider.Value = 0;
        WatermarkCropTopSlider.Value = 0;
        WatermarkCropBottomSlider.Value = 0;
        WatermarkPositionSlider.Value = 0;
        UpdateWatermarkLayoutFromControls();
    }

    private void ResetSelectedButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        Composer.ResetSelectedPosition();

    private void ImageZoomSlider_OnValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_loadingControls || _loadingImageZoom || Composer is null) return;
        Composer.SetSelectedZoom(e.NewValue);
    }

    private void DoneButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Close();

    private async void ExportPngButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var destination = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export YouTube thumbnail",
            SuggestedFileName = $"{SanitizeFileName(_projectName)}-youtube.png",
            DefaultExtension = "png",
            FileTypeChoices = [new FilePickerFileType("PNG image") { Patterns = ["*.png"] }]
        });
        var outputPath = destination?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(outputPath)) return;

        _exportCancellation?.Cancel();
        _exportCancellation?.Dispose();
        _exportCancellation = new CancellationTokenSource();
        ExportPngButton.IsEnabled = false;
        UpdateWatermarkAvailability();
        MoveImageLeftButton.IsEnabled = false;
        MoveImageRightButton.IsEnabled = false;
        ComposerStatusText.Text = "Exporting full-quality 1920×1080 PNG…";
        try
        {
            await _screenshotService.ExportYouTubeAsync(_screenshots, outputPath, DividerPath, DividerScale,
                WatermarkPath, WatermarkLayout.Clone(), _exportCancellation.Token, Composer.Splits);
            LastExportPath = outputPath;
            ComposerStatusText.Text = $"Exported · {Path.GetFileName(outputPath)}";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            ComposerStatusText.Text = $"Export error: {exception.Message}";
        }
        finally
        {
            ExportPngButton.IsEnabled = true;
            UpdateWatermarkAvailability();
            UpdateSelectedLabel();
        }
    }

    private void LoadDividerImage(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            DividerPath = string.Empty;
            DividerFileText.Text = "No divider image";
            return;
        }
        try
        {
            var image = new Bitmap(path);
            _dividerImage?.Dispose();
            _dividerImage = image;
            DividerPath = path;
            DividerFileText.Text = Path.GetFileName(path);
            Composer.DividerImage = image;
            Composer.InvalidateVisual();
        }
        catch (Exception exception)
        {
            ComposerStatusText.Text = $"Divider error: {exception.Message}";
        }
    }

    private void UpdateSelectedLabel()
    {
        _loadingImageZoom = true;
        var hasImage = Composer.SelectedIndex >= 0 && Composer.SelectedIndex < _screenshots.Count;
        ImageZoomSlider.IsEnabled = hasImage && ExportPngButton.IsEnabled;
        ImageZoomSlider.Value = hasImage ? Math.Clamp(_screenshots[Composer.SelectedIndex].Zoom, 0.1, 3) : 1;
        ImageZoomText.Text = $"{ImageZoomSlider.Value:P0}";
        _loadingImageZoom = false;
        SelectedImageText.Text = $"IMAGE {Composer.SelectedIndex + 1} OF {_screenshots.Count}";
        MoveImageLeftButton.IsEnabled = ExportPngButton.IsEnabled && Composer.SelectedIndex > 0;
        MoveImageRightButton.IsEnabled = ExportPngButton.IsEnabled && Composer.SelectedIndex < _screenshots.Count - 1;
    }

    private static string SanitizeFileName(string name)
    {
        foreach (var invalidCharacter in Path.GetInvalidFileNameChars()) name = name.Replace(invalidCharacter, '_');
        return string.IsNullOrWhiteSpace(name) ? "thumbnail" : name;
    }
}
