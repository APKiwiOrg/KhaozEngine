using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Storage;

/// <summary>How many changes of patch lead to each patch of a window, which is what its limit counts.</summary>
internal sealed class MapPatchWays
{
    readonly Dictionary<MapPatchKey, int> _changes = new();
    readonly HashSet<(MapPatchKey From, MapPatchKey To, int Changes)> _ways = new();

    internal int this[MapPatchKey key] => _changes[key];

    internal void Lead(MapPatchKey from, MapPatchKey to, int changes)
    {
        if (from != to && _ways.Add((from, to, changes))) Reach(to, _changes[from] + changes);
    }

    internal bool Reach(MapPatchKey key, int changes)
    {
        if (_changes.TryGetValue(key, out int known) && known <= changes) return false;
        _changes[key] = changes;
        return true;
    }

    /// <summary>Finds the shortest way to each patch, because one can come after a longer one, and tells how many ways it took for that.</summary>
    internal int Shorten()
    {
        int taken = 0;
        var ways = _ways.ToLookup(way => way.From);
        var open = new PriorityQueue<MapPatchKey, int>(_changes.Select(patch => (patch.Key, patch.Value)));
        var done = new HashSet<MapPatchKey>();
        while (open.TryDequeue(out MapPatchKey from, out int changes))
        {
            if (!done.Add(from)) continue;
            foreach (var way in ways[from])
            {
                taken++;
                if (Reach(way.To, changes + way.Changes)) open.Enqueue(way.To, changes + way.Changes);
            }
        }
        return taken;
    }
}
