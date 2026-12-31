using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace KhaozEngine.TileWorld;

internal sealed class TileReplayKeys<TKey> where TKey : notnull
{
    private struct Occupancy(RegionCoord region)
    {
        internal int Incoming = 1;
        internal int Retained;
        internal RegionCoord Region = region;
        internal int Unloaded;
        internal RegionCoord UnloadedRegion;
        internal int Brought;
        internal int Total => checked(Incoming + Retained + Unloaded);
    }

    private readonly Dictionary<TKey, Occupancy> _incoming = [];

    internal bool Any => _incoming.Count != 0;
    internal bool NeedsBrought
    {
        get
        {
            foreach (var (_, count) in _incoming)
                if (count.Total > 1) return true;
            return false;
        }
    }
    internal IEnumerable<TKey> Keys => _incoming.Keys;
    internal void Reserve(int count) => _incoming.EnsureCapacity(count);

    internal void Add(TKey id, RegionCoord region)
    {
        ref var count = ref CollectionsMarshal.GetValueRefOrAddDefault(_incoming, id, out bool present);
        if (present) count.Incoming++;
        else count = new(region);
    }

    internal void Retain(TKey id, RegionCoord region, int occurrences = 1)
    {
        ref var count = ref CollectionsMarshal.GetValueRefOrNullRef(_incoming, id);
        if (System.Runtime.CompilerServices.Unsafe.IsNullRef(ref count)) return;
        count.Retained += occurrences;
        count.Region = region;
    }

    internal void Remember(TKey id, RegionCoord region, int occurrences)
    {
        if (occurrences == 0) return;
        ref var count = ref CollectionsMarshal.GetValueRefOrNullRef(_incoming, id);
        if (System.Runtime.CompilerServices.Unsafe.IsNullRef(ref count)) return;
        count.Unloaded += occurrences;
        count.UnloadedRegion = region;
    }

    internal void CountBrought(TKey id, int occurrences)
    {
        ref var count = ref CollectionsMarshal.GetValueRefOrNullRef(_incoming, id);
        if (!System.Runtime.CompilerServices.Unsafe.IsNullRef(ref count)) count.Brought += occurrences;
    }

    internal void Check(Func<RegionCoord, TKey, TileWorldException> conflict)
    {
        foreach (var (id, count) in _incoming)
        {
            int total = count.Total;
            if (total <= 1 || total <= count.Brought) continue;
            throw conflict(count.Unloaded > 0 ? count.UnloadedRegion : count.Region, id);
        }
    }
}
