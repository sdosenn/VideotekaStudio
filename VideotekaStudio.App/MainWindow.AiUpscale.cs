using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

namespace VideotekaStudio.App;

public partial class MainWindow
{
    private bool _loadingAiUpscale;
    private void AiUpscaleModel_OnChanged(object? sender, SelectionChangedEventArgs e) => UpdateAiUpscaleControls();
    private void AiUpscaleBackend_OnChanged(object? sender, SelectionChangedEventArgs e) => UpdateAiUpscaleControls();
    private void AiUpscaleStrength_OnChanged(object? sender, RangeBaseValueChangedEventArgs e) => UpdateAiUpscaleControls();
    private void AiUpscaleGpu_OnChanged(object? sender, NumericUpDownValueChangedEventArgs e) => UpdateAiUpscaleControls();

    private void UpdateAiUpscaleControls()
    {
        if (AiUpscaleOptions is null || AiUpscaleModelCombo is null || AiUpscaleStrengthText is null || ExportAiTestButton is null ||
            AiUpscaleBackendCombo is null || AiUpscaleRuntimeText is null) return;
        AiUpscaleOptions.IsEnabled = AiUpscaleModelCombo.SelectedIndex == 1 && !_editorBusy;
        AiUpscaleModelCombo.IsEnabled = !_editorBusy;
        AiUpscaleStrengthText.Text = $"{AiUpscaleStrengthSlider.Value:0}%";
        AiUpscaleRuntimeText.Text = "Using " + AiUpscaleService.BackendName(new()
        { Backend = (AiUpscaleBackend)Math.Clamp(AiUpscaleBackendCombo.SelectedIndex, 0, 2) }) + " GPU";
        ExportAiTestButton.IsEnabled = !_editorBusy && _clips.Count > 0 && _exportCancellation is null;
        if (!_loadingAiUpscale) ScheduleEditCheckpoint();
    }
}
