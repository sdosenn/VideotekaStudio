using Avalonia.Input;
using Avalonia.Interactivity;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

public sealed class TransportShortcutRouter : IDisposable
{
    private readonly InputElement _root;
    private readonly Func<object?, bool> _editingText;
    private readonly Func<bool> _fullscreen;
    private readonly Action<TransportAction> _execute;
    private readonly HashSet<Key> _keysDown = [];

    public TransportShortcutRouter(InputElement root, Func<object?, bool> editingText,
        Func<bool> fullscreen, Action<TransportAction> execute)
    {
        _root = root;
        _editingText = editingText;
        _fullscreen = fullscreen;
        _execute = execute;
        // Tunneling handles Space before focused buttons and lists consume it.
        root.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        root.AddHandler(InputElement.KeyUpEvent, OnKeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        var action = TransportShortcuts.Resolve(e.Key, e.KeyModifiers, _editingText(e.Source), _fullscreen());
        if (action == TransportAction.None) return;
        e.Handled = true;
        if (_keysDown.Add(e.Key)) _execute(action);
    }

    private void OnKeyUp(object? sender, KeyEventArgs e)
    {
        if (_keysDown.Remove(e.Key)) e.Handled = true;
    }

    public void ResetPressedKeys() => _keysDown.Clear();

    public void Dispose()
    {
        _root.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
        _root.RemoveHandler(InputElement.KeyUpEvent, OnKeyUp);
        _keysDown.Clear();
    }
}
