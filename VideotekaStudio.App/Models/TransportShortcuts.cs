using Avalonia.Input;

namespace VideotekaStudio.App.Models;

public enum TransportAction { None, PlayPause, ToggleFullscreen, ExitFullscreen }

public static class TransportShortcuts
{
    public static TransportAction Resolve(Key key, KeyModifiers modifiers, bool editingText, bool fullscreen)
    {
        if (key == Key.Escape && fullscreen) return TransportAction.ExitFullscreen;
        if (editingText) return TransportAction.None;
        if (key == Key.Space && modifiers == KeyModifiers.None) return TransportAction.PlayPause;
        if ((key == Key.F && modifiers == KeyModifiers.Control) ||
            (key is Key.P or Key.F11 && modifiers == KeyModifiers.None))
            return TransportAction.ToggleFullscreen;
        return TransportAction.None;
    }
}
