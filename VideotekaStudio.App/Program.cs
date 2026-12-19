using Avalonia;
using System;

namespace VideotekaStudio.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // Before any window: opening the last project starts vspipe straight away.
        Models.ExportToolPaths.RegisterBundledPython();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder
        .Configure<App>()
        .UsePlatformDetect()
        .WithInterFont()
        .LogToTrace();
}
