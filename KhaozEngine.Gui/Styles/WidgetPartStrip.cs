using System;
using KhaozEngine.Primitives;

namespace KhaozEngine.Gui.Styles;

internal sealed class WidgetPartStrip
{
    private readonly record struct Key(Rect Bounds, string Style, int Part);

    private struct Entry
    {
        internal Key Key;
        internal WidgetPart Part;
        internal uint Frame;
    }

    private Entry[] _entries = new Entry[16];
    private int _next, _previous;
    private uint _frame = 1;

    internal void BeginFrame()
    {
        if (_next < _previous) Array.Clear(_entries, _next, _previous - _next);
        _previous = _next;
        _next = 0;
        _frame++;
    }

    internal void Reserve(int count)
    {
        int required = _next + count;
        if (required > _entries.Length) Array.Resize(ref _entries, Math.Max(required, _entries.Length * 2));
    }

    internal ref WidgetPart Next(Rect bounds, string style, int part)
    {
        Reserve(1);
        int index = _next++;
        ref Entry entry = ref _entries[index];
        var key = new Key(bounds, style, part);
        if (entry.Key != key || entry.Frame != _frame - 1)
            entry = new Entry { Key = key };
        entry.Frame = _frame;
        return ref entry.Part;
    }
}
