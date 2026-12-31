using System;
using System.Collections.Generic;
using System.Collections.Immutable;

namespace KhaozEngine.TileWorld;

internal readonly record struct TileKnownEntry(RegionCoord Key, TileDeparture Row, ulong Order);

internal readonly record struct TileKnownTime(ulong At, RegionCoord Key) : IComparable<TileKnownTime>
{
    public int CompareTo(TileKnownTime other)
    {
        int time = At.CompareTo(other.At);
        if (time != 0) return time;
        int x = Key.Rx.CompareTo(other.Key.Rx);
        return x != 0 ? x : Key.Rz.CompareTo(other.Key.Rz);
    }
}

internal readonly record struct TileKnownMark(TileKnownState State, int Notes);

internal sealed record TileKnownState(
    ImmutableDictionary<RegionCoord, TileKnownEntry> Entries,
    ImmutableSortedDictionary<ulong, RegionCoord> Order,
    ImmutableSortedSet<TileKnownTime> KnownChanges,
    ImmutableSortedSet<TileKnownTime> Departures,
    ImmutableDictionary<RegionCoord, ulong> Edits,
    ImmutableSortedSet<TileKnownTime> EditTimes,
    ImmutableStack<ulong> FreeDepartures,
    ulong LastKnown, ulong LastDeparture, ulong ForgottenThrough)
{
    internal static TileKnownState Empty { get; } = new(
        ImmutableDictionary<RegionCoord, TileKnownEntry>.Empty,
        ImmutableSortedDictionary<ulong, RegionCoord>.Empty, [], [],
        ImmutableDictionary<RegionCoord, ulong>.Empty, [], ImmutableStack<ulong>.Empty, 0, 0, 0);

    internal bool Contains(RegionCoord key) => Entries.TryGetValue(key, out var entry) && entry.Row.Known;

    internal TileKnownState Set(RegionCoord key, TileDeparture row)
    {
        var time = new TileKnownTime(row.At, key);
        if (Entries.TryGetValue(key, out var old) && old.Row.Known == row.Known)
        {
            var entries = Entries.SetItem(key, old with { Row = row });
            return row.Known
                ? this with { Entries = entries, KnownChanges = KnownChanges.Remove(new(old.Row.At, key)).Add(time) }
                : this with { Entries = entries, Departures = Departures.Remove(new(old.Row.At, key)).Add(time) };
        }

        var state = Remove(key);
        if (row.Known)
        {
            ulong order = checked(state.LastKnown + 1);
            return state with
            {
                Entries = state.Entries.Add(key, new(key, row, order)),
                KnownChanges = state.KnownChanges.Add(time),
                Order = state.Order.Add(order, key),
                LastKnown = order,
            };
        }

        ulong position = state.FreeDepartures.IsEmpty ? checked(state.LastDeparture + 1) : state.FreeDepartures.Peek();
        return state with
        {
            Entries = state.Entries.Add(key, new(key, row, position)),
            Departures = state.Departures.Add(time),
            FreeDepartures = state.FreeDepartures.IsEmpty ? state.FreeDepartures : state.FreeDepartures.Pop(),
            LastDeparture = Math.Max(state.LastDeparture, position),
        };
    }

    internal TileKnownState Remove(RegionCoord key)
    {
        if (!Entries.TryGetValue(key, out var old)) return this;
        var time = new TileKnownTime(old.Row.At, key);
        var entries = Entries.Remove(key);
        return old.Row.Known
            ? this with { Entries = entries, Order = Order.Remove(old.Order), KnownChanges = KnownChanges.Remove(time) }
            : this with { Entries = entries, Departures = Departures.Remove(time), FreeDepartures = FreeDepartures.Push(old.Order) };
    }

    internal TileKnownState SetEdit(RegionCoord key, ulong at)
    {
        var state = RemoveEdit(key);
        return state with { Edits = state.Edits.Add(key, at), EditTimes = state.EditTimes.Add(new(at, key)) };
    }

    internal TileKnownState RemoveEdit(RegionCoord key) => !Edits.TryGetValue(key, out var at) ? this :
        this with { Edits = Edits.Remove(key), EditTimes = EditTimes.Remove(new(at, key)) };
}
