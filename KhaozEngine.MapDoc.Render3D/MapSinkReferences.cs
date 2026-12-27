using System;
using System.Collections.Generic;

namespace KhaozEngine.MapDoc.Render3D;

/// <summary>The published handle of each reference, with the references of each handle beside it.</summary>
internal sealed class MapSinkReferences(IEqualityComparer<MapResourceReference>? comparer = null)
{
    readonly Dictionary<MapResourceReference, MapRenderHandle> _handles = new(comparer);
    readonly Dictionary<MapRenderHandle, List<MapResourceReference>> _references = new();
    readonly HashSet<MapResourceReference> _accepted = new(comparer);

    internal bool Contains(MapResourceReference reference) => _handles.ContainsKey(reference);
    internal bool IsAccepted(MapResourceReference reference) => _accepted.Contains(reference);
    internal bool TryGetHandle(MapResourceReference reference, out MapRenderHandle handle) => _handles.TryGetValue(reference, out handle);
    internal MapRenderHandle HandleOf(MapResourceReference reference) => _handles[reference];

    internal void Bind(MapResourceReference reference, MapRenderHandle handle)
    {
        if (_handles.TryGetValue(reference, out var previous))
        {
            if (previous == handle) return;
            var remaining = _references[previous];
            remaining.Remove(reference);
            if (remaining.Count == 0) _references.Remove(previous);
        }
        _handles[reference] = handle;
        if (!_references.TryGetValue(handle, out var references)) _references.Add(handle, references = new(1));
        references.Add(reference);
    }

    internal void Accept(IEnumerable<MapResourceReference> references)
    {
        _accepted.Clear();
        _accepted.UnionWith(references);
        DropUnaccepted();
    }

    internal void DropUnaccepted()
    {
        Predicate<MapResourceReference> drop = reference => !_accepted.Contains(reference) && _handles.Remove(reference);
        foreach (var (handle, references) in _references)
            if (references.RemoveAll(drop) > 0 && references.Count == 0) _references.Remove(handle);
    }

    internal void Release(MapRenderHandle handle)
    {
        if (!_references.Remove(handle, out var references)) return;
        foreach (var reference in references)
        {
            _handles.Remove(reference);
            _accepted.Remove(reference);
        }
    }
}
