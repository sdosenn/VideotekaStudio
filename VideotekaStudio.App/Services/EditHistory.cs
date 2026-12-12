namespace VideotekaStudio.App.Services;

public sealed class EditHistory<T>(Func<T, string> getKey, int capacity = 100)
{
    private readonly List<T> _undo = [];
    private readonly List<T> _redo = [];
    private T _current = default!;
    private bool _initialized;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public void Reset(T current)
    {
        _undo.Clear();
        _redo.Clear();
        _current = current;
        _initialized = true;
    }

    public void Record(T current)
    {
        if (!_initialized) { Reset(current); return; }
        if (getKey(current) == getKey(_current)) { _current = current; return; }
        _undo.Add(_current);
        if (_undo.Count > capacity) _undo.RemoveAt(0);
        _current = current;
        _redo.Clear();
    }

    public T Undo()
    {
        if (!CanUndo) throw new InvalidOperationException("Nothing to undo.");
        _redo.Add(_current);
        _current = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        return _current;
    }

    public T Redo()
    {
        if (!CanRedo) throw new InvalidOperationException("Nothing to redo.");
        _undo.Add(_current);
        _current = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        return _current;
    }
}
