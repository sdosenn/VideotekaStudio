using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using VideotekaStudio.App.Services;

namespace VideotekaStudio.App;

// Asked before an export that uses UVR when it is not installed: the model has no license, so it is
// downloaded once on the user's machine instead of shipping with the app.
public sealed class UvrDownloadWindow : Window
{
    private readonly TextBlock _status = new() { Foreground = new SolidColorBrush(Color.Parse("#9AA1AC")), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly ProgressBar _progress = new() { IsIndeterminate = true, IsVisible = false, Height = 6 };
    private readonly Button _download = new() { Content = "Download", Classes = { "accent" }, MinWidth = 110, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly Button _cancel = new() { Content = "Cancel", MinWidth = 110, HorizontalContentAlignment = HorizontalAlignment.Center };
    private CancellationTokenSource? _installing;

    public UvrDownloadWindow()
    {
        Title = "UVR Denoise-Debleed";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Content = new StackPanel
        {
            Margin = new Thickness(20), Spacing = 12,
            Children =
            {
                new TextBlock { Text = "UVR Denoise-Debleed needs a one-time download", FontSize = 16, FontWeight = FontWeight.SemiBold },
                new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    Text = "This project uses the AI audio denoise. Its model (Mel-Band RoFormer by Gabox) is published " +
                           "without a license, so it cannot be shipped with Videoteka Studio. It can be downloaded from its " +
                           "author's page and prepared on this computer once: about 1.5 GB is downloaded, about 1.3 GB " +
                           "stays on disk, and it takes a few minutes.\n\nDownload it now?"
                },
                _progress,
                _status,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { _cancel, _download } }
            }
        };
        _download.Click += async (_, _) => await InstallAsync();
        _cancel.Click += (_, _) => Close(false);
        Closing += (_, _) => _installing?.Cancel();
    }

    private async Task InstallAsync()
    {
        _download.IsEnabled = false;
        _progress.IsVisible = true;
        _status.Text = "Starting…";
        using var cancel = _installing = new CancellationTokenSource();
        try
        {
            await UvrDenoiseService.InstallAsync(line => Dispatcher.UIThread.Post(() => _status.Text = line), cancel.Token);
            _installing = null;
            Close(true);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            _installing = null;
            _progress.IsVisible = false;
            _status.Text = error.Message.Split('\n').LastOrDefault(line => line.Length > 0) ?? error.Message;
            ToolTip.SetTip(_status, error.Message);
            _download.Content = "Retry";
            _download.IsEnabled = true;
        }
    }
}
