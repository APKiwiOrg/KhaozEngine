using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

internal sealed class TileReplayKeys<TKey> where TKey : notnull
{
    private sealed class Occupancy(RegionCoord region)
    {
        internal int Incoming = 1;
        internal int Retained;
        internal RegionCoord Region = region;
    }

    private readonly Dictionary<TKey, Occupancy> _incoming = [];

    internal bool Any => _incoming.Count != 0;

    internal void Add(TKey id, RegionCoord region)
    {
        if (_incoming.TryGetValue(id, out var count)) count.Incoming++;
        else _incoming.Add(id, new(region));
    }

    internal void Retain(TKey id, RegionCoord region)
    {
        if (!_incoming.TryGetValue(id, out var count)) return;
        count.Retained++;
        count.Region = region;
    }

    internal void Check(Func<TKey, (int Count, RegionCoord Region)> unloaded, Func<TKey, int> brought,
        Func<RegionCoord, TKey, TileWorldException> conflict)
    {
        foreach (var (id, count) in _incoming)
        {
            var hidden = unloaded(id);
            int total = checked(count.Incoming + count.Retained + hidden.Count);
            if (total <= 1 || total <= brought(id)) continue;
            throw conflict(hidden.Count > 0 ? hidden.Region : count.Region, id);
        }
    }
}
