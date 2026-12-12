using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

namespace VideotekaStudio.App;

public partial class MainWindow
{
    private readonly RecentProjectsService _recentProjectsService = new();
    private List<RecentProjectCard> _recentProjectCards = [];

    private void InitializeRecentProjects()
    {
        RefreshRecentProjects();
        Closing += (_, _) =>
        {
            foreach (var card in _recentProjectCards) card.Preview?.Dispose();
        };
    }

    private void RefreshRecentProjects()
    {
        var cards = new List<RecentProjectCard>();
        RecentProjectsMenu.Items.Clear();
        foreach (var project in _recentProjectsService.Load())
        {
            Bitmap? preview = null;
            try
            {
                var previewPath = _recentProjectsService.PreviewPath(project.Path);
                if (File.Exists(previewPath)) preview = new Bitmap(previewPath);
            }
            catch (Exception exception)
            {
                System.Diagnostics.Debug.WriteLine($"Recent project preview could not be loaded: {exception.Message}");
            }
            var card = new RecentProjectCard
            {
                Path = project.Path,
                Name = string.IsNullOrWhiteSpace(project.Name) ? Path.GetFileNameWithoutExtension(project.Path) : project.Name,
                Preview = preview,
                IsAvailable = File.Exists(project.Path)
            };
            cards.Add(card);
            var item = new MenuItem { Header = $"{cards.Count}. {card.Name}", Tag = card.Path, IsEnabled = card.IsAvailable };
            ToolTip.SetTip(item, card.Path);
            item.Click += RecentProject_OnClick;
            RecentProjectsMenu.Items.Add(item);
        }
        StartupRecentProjects.ItemsSource = cards;
        EmptyRecentProjectsText.IsVisible = cards.Count == 0;
        foreach (var card in _recentProjectCards) card.Preview?.Dispose();
        _recentProjectCards = cards;
        UpdateRecentProjectsAvailability();
    }

    private void UpdateRecentProjectsAvailability()
    {
        RecentProjectsMenu.IsEnabled = !_editorBusy && _recentProjectCards.Count > 0;
        StartupRecentProjects.IsEnabled = !_editorBusy;
    }

    private void RememberProject(string path, bool projectHasScreenshots)
    {
        try
        {
            _recentProjectsService.Record(path, _projectName);
            if (!projectHasScreenshots) _recentProjectsService.ClearPreview(path);
            else if (_screenshots.FirstOrDefault()?.Thumbnail is { } thumbnail)
            {
                using var stream = new MemoryStream();
                thumbnail.Save(stream, PngBitmapEncoderOptions.Default);
                _recentProjectsService.SavePreview(path, stream.ToArray());
            }
            StartupRecentStatusText.Text = string.Empty;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StartupRecentStatusText.Text = $"Could not update recent projects: {exception.Message}";
            ExportStatusText.Text = $"Project opened/saved, but recent projects could not be updated: {exception.Message}";
        }
        RefreshRecentProjects();
    }

    private void RemoveRecentProject_OnClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_editorBusy || _restoringEditHistory || sender is not Control { Tag: string path }) return;
        try
        {
            _recentProjectsService.Remove(path);
            RefreshRecentProjects();
            StartupRecentStatusText.Text = string.Empty;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StartupRecentStatusText.Text = $"Could not remove recent project: {exception.Message}";
        }
    }

    private async void RecentProject_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_editorBusy || _restoringEditHistory || sender is not Control { Tag: string path }) return;
        if (!await ConfirmDiscardProjectAsync()) return;
        await OpenProjectAsync(path);
    }
}
