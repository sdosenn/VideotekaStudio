using VideotekaStudio.App.Services;

namespace VideotekaStudio.App;

public partial class MainWindow
{
    private readonly ExportPreferencesService _exportPreferencesService = new();
    private void SaveExportPreferences()
    {
        if (!_historyReady || _restoringEditHistory) return;
        try { _exportPreferencesService.Save(ReadExportSettings()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { System.Diagnostics.Debug.WriteLine($"Export preferences: {e.Message}"); }
    }
}
