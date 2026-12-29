using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

/// <summary>Which regions hold a marker of a name. A write only notes its region, and the next lookup reads it.</summary>
internal sealed class TileMarkerDirectory
{
    // Readers may look a marker up while the one writer writes.
    private readonly object _sync = new();
    private readonly Dictionary<string, HashSet<RegionCoord>> _holders = [];
    private readonly Dictionary<RegionCoord, string[]> _held = [];
    private readonly HashSet<RegionCoord> _stale = [];

    internal void Stale(RegionCoord key)
    {
        lock (_sync) _stale.Add(key);
    }

    /// <summary>The first marker of this name, in the arrival order of the regions.</summary>
    internal TileMarker? First(TileWorldDocument world, string name)
    {
        lock (_sync)
        {
            if (Find(world, TileFileText.Spelling(name)) is not { } keys) return null;
            TileMarker? found = null;
            ulong joined = 0;
            foreach (var key in keys)
            {
                if (world.GetRegion(key) is not { } region || (found is not null && joined <= region.JoinedAt)) continue;
                foreach (var marker in region.Markers.Items)
                {
                    if (marker.Name != name) continue;
                    (found, joined) = (marker, region.JoinedAt);
                    break;
                }
            }
            return found;
        }
    }

    /// <summary>The loaded regions that hold a marker which a file would spell so.</summary>
    internal List<TileRegion> Holding(TileWorldDocument world, string spelling)
    {
        lock (_sync)
        {
            var regions = new List<TileRegion>();
            if (Find(world, spelling) is { } keys)
                foreach (var key in keys)
                    if (world.GetRegion(key) is { } region) regions.Add(region);
            return regions;
        }
    }

    private HashSet<RegionCoord>? Find(TileWorldDocument world, string spelling)
    {
        foreach (var key in _stale) Read(world, key);
        _stale.Clear();
        return _holders.GetValueOrDefault(spelling);
    }

    private void Read(TileWorldDocument world, RegionCoord key)
    {
        if (_held.Remove(key, out var old))
            foreach (string name in old)
                if (_holders.TryGetValue(name, out var keys) && keys.Remove(key) && keys.Count == 0)
                    _holders.Remove(name);
        if (world.GetRegion(key) is not { Markers.Count: > 0 } region) return;

        var names = new List<string>(region.Markers.Count);
        foreach (var marker in region.Markers.Items)
        {
            if (marker.Name is null) continue;
            string name = TileFileText.Spelling(marker.Name);
            names.Add(name);
            if (!_holders.TryGetValue(name, out var keys)) _holders.Add(name, keys = []);
            keys.Add(key);
        }
        _held.Add(key, names.ToArray());
    }
}
