using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Linq;

namespace KhaozEngine.TileWorld;

/// <summary>A changed region's current source entry or its departure from the document.</summary>
internal readonly record struct TileDeparture(ulong At, bool Known, string? FileHash);

/// <summary>The known region hashes in arrival order and the history of regions that left.</summary>
internal sealed class TileKnownRegions(TileWorldDocument world) : IReadOnlyDictionary<RegionCoord, string>
{
    private TileKnownState _state = TileKnownState.Empty;
    private readonly TileEditNotes<RegionCoord> _notes = new();
    private bool _shared;

    internal TileKnownMark Capture()
    {
        _shared = true;
        return new(_state, _notes.Count);
    }

    internal void Begin() => _notes.Begin();
    internal void End() => _notes.End();
    internal ReadOnlySpan<RegionCoord> Affected(TileKnownMark mark) => _notes.Since(mark.Notes);

    internal void PutBack(TileKnownMark mark)
    {
        _state = mark.State;
        _notes.Discard(mark.Notes);
        _shared = true;
    }

    private TileKnownState Writable() =>
        _shared && !_state.FreeDepartures.IsEmpty ? _state with { FreeDepartures = ImmutableStack<ulong>.Empty } : _state;

    public int Count => _state.Order.Count;
    public IEnumerable<RegionCoord> Keys => _state.Order.Values;
    public IEnumerable<string> Values => Entries(_state).Select(static entry => entry.Value);

    public string this[RegionCoord key]
    {
        get => TryGetValue(key, out var hash) ? hash : throw new KeyNotFoundException();
        set => WriteKnown(key, value);
    }

    public bool ContainsKey(RegionCoord key) => _state.Entries.TryGetValue(key, out var entry) && entry.Row.Known;

    public bool TryGetValue(RegionCoord key, [MaybeNullWhen(false)] out string value)
    {
        bool found = _state.Entries.TryGetValue(key, out var entry) && entry.Row.Known;
        value = found ? entry.Row.FileHash! : null;
        return found;
    }

    public IEnumerator<KeyValuePair<RegionCoord, string>> GetEnumerator() => Entries(_state).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private static IEnumerable<KeyValuePair<RegionCoord, string>> Entries(TileKnownState state)
    {
        foreach (var key in state.Order.Values) yield return new(key, state.Entries[key].Row.FileHash!);
    }

    internal void Add(RegionCoord key, string hash)
    {
        if (ContainsKey(key)) throw new ArgumentException("The region is known already.", nameof(key));
        WriteKnown(key, hash);
    }

    internal bool Remove(RegionCoord key)
    {
        if (!ContainsKey(key)) return false;
        var state = Prepare(key).Set(key, new(world.Now + 1, false, null));
        world.Tick();
        world.RegionMembershipChanged();
        Apply(key, state);
        return true;
    }

    internal void Clear()
    {
        if (Count == 0) return;
        _notes.Reserve(Count);
        var state = Writable();
        ulong at = world.Now + 1;
        foreach (var key in _state.Order.Values)
        {
            world.NoteSavedRegion(key);
            state = state.Set(key, new(at, false, null));
        }
        world.Tick();
        world.RegionMembershipChanged();
        foreach (var key in _state.Order.Values) _notes.Add(key);
        Install(state);
    }

    internal TileKnownState PrepareArrival(RegionCoord key) => Prepare(key).Remove(key);

    internal void Arrived(RegionCoord key, TileKnownState state)
    {
        if (ContainsKey(key)) world.Tick();
        world.RegionMembershipChanged();
        Apply(key, state);
    }

    internal TileKnownState PrepareDeparture(RegionCoord key, ulong editedAt, bool edited, bool deleted, string? savedHash)
    {
        ulong at = world.Now + 1;
        var state = Prepare(key);
        TileDeparture row = !deleted && ContainsKey(key) ? state.Entries[key].Row with { At = at } : new(at, false, null);
        state = state.Set(key, row);

        ulong edit = edited ? at : editedAt;
        if (deleted || edit > state.ForgottenThrough && edit > state.Edits.GetValueOrDefault(key))
            state = state.SetEdit(key, edit);
        return savedHash is null ? state : state.Set(key, new(at + 1, true, savedHash));
    }

    internal void Departed(RegionCoord key, TileKnownState state, bool edited, bool becomesKnown)
    {
        if (edited) world.TickAuthored();
        else world.Tick();
        world.RegionMembershipChanged();
        if (becomesKnown)
        {
            if (!ContainsKey(key)) world.RegionMembershipChanged();
            world.Tick();
        }
        Apply(key, state);
    }

    internal void Deleted(RegionCoord key)
    {
        var state = PrepareDeparture(key, 0, edited: true, deleted: true, savedHash: null);
        Departed(key, state, edited: true, becomesKnown: false);
    }

    internal IReadOnlyDictionary<RegionCoord, TileDeparture> Since(ulong? time)
    {
        Dictionary<RegionCoord, TileDeparture>? result = null;
        var state = _state;
        if (time is null)
        {
            foreach (var key in state.Order.Values) (result ??= []).Add(key, state.Entries[key].Row);
        }
        else
        {
            Collect(state.KnownChanges, time.Value, known: true);
            Collect(state.Departures, time.Value, known: false);
        }
        return result is null ? ReadOnlyDictionary<RegionCoord, TileDeparture>.Empty : result;

        void Collect(ImmutableSortedSet<TileKnownTime> times, ulong after, bool known)
        {
            List<TileKnownEntry>? changes = null;
            for (int i = times.Count - 1; i >= 0; i--)
            {
                var (at, key) = times[i];
                if (at <= after) break;
                if (!known && world.GetRegion(key) is not null) continue;
                (changes ??= []).Add(state.Entries[key]);
            }
            if (changes is null) return;
            changes.Sort(static (a, b) => a.Order.CompareTo(b.Order));
            foreach (var entry in changes) (result ??= []).Add(entry.Key, entry.Row);
        }
    }

    internal bool EditedSince(RegionCoord key, ulong time) =>
        world.GetRegion(key)?.EditedAt > time || _state.Edits.GetValueOrDefault(key) > time;

    internal void Forget(ulong upTo)
    {
        var state = Writable();
        List<TileKnownEntry>? expired = null;
        foreach (var (at, key) in state.Departures)
        {
            if (at > upTo) break;
            (expired ??= []).Add(state.Entries[key]);
        }
        if (expired is not null)
        {
            expired.Sort(static (a, b) => a.Order.CompareTo(b.Order));
            foreach (var entry in expired) state = state.Remove(entry.Key);
        }
        if (!state.EditTimes.IsEmpty)
            foreach (var (at, key) in state.EditTimes)
            {
                if (at > upTo) break;
                state = state.RemoveEdit(key);
            }
        if (upTo > state.ForgottenThrough) state = state with { ForgottenThrough = upTo };
        Install(state);
    }

    private void WriteKnown(RegionCoord key, string hash)
    {
        var state = Prepare(key).Set(key, new(world.Now + 1, true, hash));
        if (!ContainsKey(key)) world.RegionMembershipChanged();
        world.Tick();
        Apply(key, state);
    }

    private TileKnownState Prepare(RegionCoord key)
    {
        _notes.Reserve();
        world.NoteSavedRegion(key);
        return Writable();
    }

    private void Apply(RegionCoord key, TileKnownState state)
    {
        _notes.Add(key);
        Install(state);
    }

    private void Install(TileKnownState state)
    {
        _state = state;
        _shared = false;
    }
}
