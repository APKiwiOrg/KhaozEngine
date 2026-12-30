using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;

namespace KhaozEngine.TileWorld;

/// <summary>The regions of a collision map. One writer changes them while other threads look them up without a lock.</summary>
internal sealed class TileCollisionRegions
{
    /// <summary>A region in the table. It joins once and leaves once, so a reader that stands on it still gets to the rest.</summary>
    internal sealed unsafe class Node(RegionCoord region, TileNativeBlock flags)
    {
        internal readonly RegionCoord Region = region;
        internal readonly TileNativeBlock Flags = flags;
        private readonly ushort* _values = (ushort*)flags.Data;
        internal Node? Next;
        internal int Slot;

        internal ushort Read(int index)
        {
            ushort value = Volatile.Read(ref _values[index]);
            GC.KeepAlive(this);
            return value;
        }
    }

    /// <summary>A region that joins with its node, or leaves when it has none.</summary>
    internal readonly record struct Change(RegionCoord Region, Node? Joining);

    // A walk copies the keys, so it and the writer take turns on the fields below.
    private readonly Lock _order = new();
    // The key order that a Dictionary written in place would have, which the native bake follows too.
    private RegionCoord?[] _slots = [];
    private int[] _free = [];
    private int _used, _freed;

    private volatile Node?[] _heads = new Node?[1];
    private volatile int _count;

    internal int Count => _count;

    internal Node? Find(RegionCoord region)
    {
        Node?[] heads = _heads;
        Node? node = Volatile.Read(ref heads[Head(region, heads.Length)]);
        while (node is not null && node.Region != region) node = Volatile.Read(ref node.Next);
        return node;
    }

    /// <summary>The regions at this moment, in their order.</summary>
    internal RegionCoord[] Keys()
    {
        lock (_order)
        {
            var keys = new RegionCoord[_count];
            int at = 0;
            foreach (var slot in _slots.AsSpan(0, _used))
                if (slot is { } region) keys[at++] = region;
            return keys;
        }
    }

    /// <summary>Makes the nodes and the room that <see cref="Apply"/> needs for these changes.</summary>
    internal Change[] Prepare(ReadOnlySpan<TileCollisionChange> changes)
    {
        if (changes.IsEmpty) return [];
        var prepared = new Change[changes.Length];
        int count = _count, peak = count;
        for (int i = 0; i < prepared.Length; i++)
        {
            (RegionCoord region, TileNativeBlock? flags) = changes[i];
            prepared[i] = new(region, flags is null ? null : new(region, flags));
            peak = Math.Max(peak, count += flags is null ? -1 : 1);
        }
        Reserve(peak);
        return prepared;
    }

    /// <summary>What takes these changes back, prepared before they are applied.</summary>
    internal Change[] PrepareReturn(ReadOnlySpan<TileCollisionChange> changes)
    {
        if (changes.IsEmpty) return [];
        var prepared = new Change[changes.Length];
        for (int i = 0; i < prepared.Length; i++)
        {
            (RegionCoord region, TileNativeBlock? flags) = changes[^(i + 1)];
            prepared[i] = new(region, flags is null ? new(region, Find(region)!.Flags) : null);
        }
        return prepared;
    }

    /// <summary>Takes the turn of the writer. The first wait for it needs memory, so take it before C++ makes the same change.</summary>
    internal Lock.Scope Hold() => _order.EnterScope();

    /// <summary>Applies prepared changes once. Under <see cref="Hold"/> it cannot fail.</summary>
    internal void Apply(Change[] changes)
    {
        if (changes.Length == 0) return;
        lock (_order)
            foreach ((RegionCoord region, Node? joining) in changes)
                if (joining is null) Remove(region);
                else Add(joining);
    }

    private void Add(Node node)
    {
        node.Slot = _freed == 0 ? _used++ : _free[--_freed];
        _slots[node.Slot] = node.Region;
        _count++;
        ref Node? head = ref _heads[Head(node.Region, _heads.Length)];
        node.Next = head;
        Volatile.Write(ref head, node);
    }

    private void Remove(RegionCoord region)
    {
        ref Node? link = ref _heads[Head(region, _heads.Length)];
        while (link!.Region != region) link = ref link.Next;
        Node node = link;
        _slots[node.Slot] = null;
        _free[_freed++] = node.Slot;
        _count--;
        // The node keeps its own link for a reader that stands on it.
        Volatile.Write(ref link, node.Next);
    }

    private void Reserve(int count)
    {
        if (_slots.Length < count)
        {
            int room = Math.Max(count, 2 * _slots.Length);
            var free = new int[room];
            _free.AsSpan(0, _freed).CopyTo(free);
            var slots = new RegionCoord?[room];
            _slots.AsSpan(0, _used).CopyTo(slots);
            lock (_order) (_slots, _free) = (slots, free);
        }

        Node?[] old = _heads;
        if (old.Length >= count) return;
        var heads = new Node?[(int)BitOperations.RoundUpToPowerOf2((uint)count)];
        foreach (Node? first in old)
            for (Node? node = first; node is not null; node = node.Next)
            {
                // Its own nodes, because a reader may still walk the old chains.
                ref Node? head = ref heads[Head(node.Region, heads.Length)];
                head = new(node.Region, node.Flags) { Slot = node.Slot, Next = head };
            }
        _heads = heads;
    }

    // The upper bits of one product over both coordinates. Mixing two products put neighbours into one chain.
    private static int Head(RegionCoord region, int heads) =>
        (int)((((ulong)(uint)region.Rz << 32 | (uint)region.Rx) * 0x9E3779B97F4A7C15UL) >> 40) & (heads - 1);
}
