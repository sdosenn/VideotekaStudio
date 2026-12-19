using Avalonia.Controls;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

namespace VideotekaStudio.App;

// Export › GPU: one GPU, by name, for the encoder, QTGMC's Vulkan interpolation, UVR and live capture.
public partial class MainWindow
{
    private string? _savedGpuName;
    private int _savedQtgmcGpuIndex;
    private bool _selectingGpu;

    private async Task LoadGpusAsync()
    {
        var gpus = await GpuService.ListAsync();
        GpuCombo.ItemsSource = gpus;
        GpuCombo.PlaceholderText = gpus.Count == 0 ? "No Vulkan GPU found" : "Choose a GPU";
        if (gpus.Count == 0) GpuStatusText.Text = "No GPU was found; export uses the encoder from Preferences.";
        SelectSavedGpu();
    }

    // The saved GPU by name; else the one whose encoder is installed; else the first.
    private void SelectSavedGpu()
    {
        if (GpuCombo.ItemsSource is not IReadOnlyList<GpuDevice> { Count: > 0 } gpus) return;
        var choice = gpus.FirstOrDefault(gpu => gpu.Name == _savedGpuName)
            ?? gpus.FirstOrDefault(gpu => gpu.Vendor == ExportToolPaths.VendorOf(_toolPaths.Encoder) && GpuService.EncoderFor(gpu) is not null)
            ?? gpus.FirstOrDefault(gpu => GpuService.EncoderFor(gpu) is not null)
            ?? gpus[0];
        _selectingGpu = true;
        try
        {
            if (!ReferenceEquals(GpuCombo.SelectedItem, choice)) GpuCombo.SelectedItem = choice;
            else ApplyGpu(choice);
        }
        finally { _selectingGpu = false; }
    }

    private void GpuCombo_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (GpuCombo.SelectedItem is not GpuDevice gpu) return;
        ApplyGpu(gpu);
        if (!_selectingGpu)
        {
            _savedGpuName = gpu.Name;
            SaveExportPreferences();
        }
    }

    private void ApplyGpu(GpuDevice gpu)
    {
        UvrDenoiseService.Gpu = gpu.Vendor;
        var encoder = GpuService.EncoderFor(gpu);
        if (encoder is not null && encoder != _toolPaths.Encoder)
        {
            _toolPaths = _toolPaths with { Encoder = encoder };
            ToolPathsChanged();
        }
        GpuStatusText.Text = encoder is not null
            ? $"Encoder {ExportToolPaths.EncoderName(ExportToolPaths.VendorOf(encoder))}; GPU interpolation, UVR and live capture also use this GPU."
            : gpu.Vendor is { } vendor
                ? $"No encoder for this GPU yet. Run: tools/setup.py --add-encoder {GpuService.SetupName(vendor)}"
                : "Unknown GPU vendor: export keeps the encoder from Preferences.";
    }
}
