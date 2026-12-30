using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

/// <summary>The regions of a collision map at one moment. A write makes the next one, so a reader needs no lock.</summary>
internal sealed class TileCollisionRegions
{
    internal static readonly TileCollisionRegions Empty = new([], [], []);

    private readonly record struct Entry(TileNativeBlock Flags, int Slot);

    private readonly Dictionary<RegionCoord, Entry> _entries;
    // The key order that a Dictionary written in place would have, which the native bake follows too.
    private readonly RegionCoord?[] _slots;
    private readonly int[] _free;

    private TileCollisionRegions(Dictionary<RegionCoord, Entry> entries, RegionCoord?[] slots, int[] free) =>
        (_entries, _slots, _free) = (entries, slots, free);

    internal int Count => _entries.Count;

    internal IEnumerable<RegionCoord> Keys
    {
        get
        {
            foreach (var slot in _slots)
                if (slot is { } region) yield return region;
        }
    }

    internal TileNativeBlock? Block(RegionCoord region) => _entries.TryGetValue(region, out var entry) ? entry.Flags : null;

    internal TileCollisionRegions With(ReadOnlySpan<TileCollisionChange> changes)
    {
        if (changes.IsEmpty) return this;
        var entries = new Dictionary<RegionCoord, Entry>(_entries.Count + changes.Length);
        foreach (var (region, entry) in _entries) entries.Add(region, entry);
        List<RegionCoord?> slots = [.. _slots];
        List<int> free = [.. _free];
        foreach ((RegionCoord region, TileNativeBlock? flags) in changes)
        {
            bool held = entries.TryGetValue(region, out var entry);
            if (flags is null)
            {
                if (!held) continue;
                entries.Remove(region);
                slots[entry.Slot] = null;
                free.Add(entry.Slot);
                continue;
            }
            if (!held) entry = new(flags, Take(region));
            entries[region] = entry with { Flags = flags };
        }
        return new(entries, [.. slots], [.. free]);

        int Take(RegionCoord region)
        {
            if (free.Count == 0)
            {
                slots.Add(region);
                return slots.Count - 1;
            }
            int slot = free[^1];
            free.RemoveAt(free.Count - 1);
            slots[slot] = region;
            return slot;
        }
    }
}
