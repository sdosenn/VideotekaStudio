using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App;

public sealed record ToolPaths(string Vspipe, string Encoder, string Plugins);

// Options › Preferences: where export finds its tools. Returns the new paths on Save, null on Cancel.
public partial class PreferencesWindow : Window
{
    private static readonly IBrush Found = new SolidColorBrush(Color.Parse("#6FBF73"));
    private static readonly IBrush Missing = new SolidColorBrush(Color.Parse("#E5736B"));

    public PreferencesWindow() : this(new ToolPaths(ExportToolPaths.Vspipe, ExportToolPaths.QsvEnc, ExportToolPaths.Plugins)) { }

    public PreferencesWindow(ToolPaths paths)
    {
        InitializeComponent();
        Show(paths);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close(null);
        };
    }

    private void Show(ToolPaths paths)
    {
        VspipePathInput.Text = paths.Vspipe;
        EncoderPathInput.Text = paths.Encoder;
        PluginPathInput.Text = paths.Plugins;
    }

    private void PathInput_OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (VspipeStatus is null || EncoderStatus is null || PluginStatus is null) return;
        Mark(VspipeStatus, File.Exists(VspipePathInput.Text?.Trim()));
        var encoder = EncoderPathInput.Text?.Trim();
        Mark(EncoderStatus, File.Exists(encoder));
        if (EncoderStatus.Text == "Found" && encoder is not null)
            EncoderStatus.Text = $"Found · {ExportToolPaths.EncoderLabel(ExportToolPaths.VendorOf(encoder))}";
        Mark(PluginStatus, Directory.Exists(PluginPathInput.Text?.Trim()));
    }

    private static void Mark(TextBlock status, bool found)
    {
        status.Text = found ? "Found" : "Not found";
        status.Foreground = found ? Found : Missing;
    }

    private async Task Browse(TextBox input, bool folder, string title)
    {
        var start = input.Text?.Trim() is { Length: > 0 } current
            ? await StorageProvider.TryGetFolderFromPathAsync(folder ? current : Path.GetDirectoryName(current) ?? current) : null;
        if (folder)
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, SuggestedStartLocation = start });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path) input.Text = path;
        }
        else
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, SuggestedStartLocation = start });
            if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) input.Text = path;
        }
    }

    private async void BrowseVspipe_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        await Browse(VspipePathInput, false, "Choose vspipe");

    private async void BrowseEncoder_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        await Browse(EncoderPathInput, false, "Choose the video encoder");

    private async void BrowsePlugins_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        await Browse(PluginPathInput, true, "Choose the VapourSynth plug-in folder");

    private void ResetButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        Show(new ToolPaths(ExportToolPaths.Vspipe, ExportToolPaths.QsvEnc, ExportToolPaths.Plugins));

    private void CancelButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Close(null);

    private void SaveButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        Close(new ToolPaths(VspipePathInput.Text?.Trim() ?? "", EncoderPathInput.Text?.Trim() ?? "", PluginPathInput.Text?.Trim() ?? ""));
}
