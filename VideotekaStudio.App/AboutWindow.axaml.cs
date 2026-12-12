using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace VideotekaStudio.App;

public partial class AboutWindow : Window
{
    private const string RepositoryUrl = "https://github.com/sdosenn/VideotekaStudio";
    private const string SupportUrl = "https://ko-fi.com/sinisinavideoteka";

    public AboutWindow()
    {
        InitializeComponent();
        VersionText.Text = VersionShadow.Text = App.VersionText;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
    }

    private void NoticesLink_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var showNotices = !NoticesPanel.IsVisible;
        if (showNotices && NoticesList.Children.Count == 0) LoadNotices();
        NoticesPanel.IsVisible = showNotices;
        Picture.IsVisible = VersionOverlay.IsVisible = !showNotices;
        NoticesLink.Content = showNotices ? "Back" : "Credits and licenses";
    }

    private static readonly (string Name, string Author, string License)[] Credits =
    [
        ("Avalonia", "AvaloniaUI", "MIT"),
        ("FFmpeg", "FFmpeg developers", "LGPL-2.1+ / GPL"),
        ("VapourSynth", "Fredrik Mellbin", "LGPL-2.1"),
        ("QSVEncC", "rigaya", "MIT"),
        ("DFTTest API4 (patched)", "RyougiKukoc", "GPL-3.0"),
        ("NNEDI3 Vulkan", "HolyWu", "GPL-3.0"),
        ("vs-mlrt", "AmusementClub", "GPL-3.0"),
        ("Real-ESRGAN", "Xintao Wang", "BSD-3-Clause"),
        ("OpenVINO, oneTBB", "Intel", "Apache-2.0"),
        ("Audacity Noise Reduction (adapted)", "Dominic Mazzoni, Paul Licameli", "GPL-2.0+"),
        ("UVR Denoise-Debleed model", "Gabox", "No license given"),
        ("Music-Source-Separation-Training", "ZFTurbo", "MIT"),
        ("PyTorch", "PyTorch contributors", "BSD-3-Clause"),
        ("Level Zero loader", "Intel", "MIT"),
        ("OpenFX API headers", "Academy Software Foundation", "BSD-3-Clause")
    ];

    private void LoadNotices()
    {
        NoticesList.Children.Add(new TextBlock { Text = "Credits and licenses", FontSize = 14, FontWeight = FontWeight.SemiBold, Margin = new Avalonia.Thickness(0, 0, 0, 8) });
        var muted = new SolidColorBrush(Color.Parse("#8E939C"));
        foreach (var (name, author, license) in Credits)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Avalonia.Thickness(0, 0, 0, 6) };
            row.Children.Add(new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = name, FontSize = 12 },
                    new TextBlock { Text = author, FontSize = 11, Foreground = muted }
                }
            });
            var licenseText = new TextBlock { Text = license, FontSize = 11, Foreground = muted, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };
            Grid.SetColumn(licenseText, 1);
            row.Children.Add(licenseText);
            NoticesList.Children.Add(row);
        }
        NoticesList.Children.Add(new TextBlock { Text = "Full license texts: third-party/", FontSize = 11, Foreground = muted, Margin = new Avalonia.Thickness(0, 6, 0, 0) });
    }

    private async void RepositoryButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        await Launcher.LaunchUriAsync(new Uri(RepositoryUrl));

    private async void SupportButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        await Launcher.LaunchUriAsync(new Uri(SupportUrl));

    private void CloseButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Close();
}
