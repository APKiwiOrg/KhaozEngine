using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_worldstore_change_cause;
using static KhaozEngine.TileWorld.TileBlockAction;

namespace KhaozEngine.TileWorld;

internal enum TileTransition { Create, Attach, Restore, Detach, Delete, Unload, Compare }

internal sealed class TileResidencyJournal
{
    private readonly record struct Observation(TileRegion? Body, TileRegionRows? Rows, bool Unloaded, string? Hash)
    {
        internal bool Same(TileRegion? body, bool unloaded, string? hash) =>
            Body == body && Unloaded == unloaded && Hash == hash &&
            (body is null || TileRegionImage.Matches(Rows!, body, TileReadScope.Full));

        internal static TileRegionRows? Freeze(TileRegion? body)
        {
            if (body is null) return null;
            var staged = TileRegionRows.Stage(body);
            for (int i = 0; i < body.Planes.Length; i++)
                if (body.Planes[i] is null) staged.LayerCoverage[i] = 0;
            return TileRegionRows.Decode(staged.Encode());
        }
    }

    private readonly record struct Delta(ulong Serial, bool Source, bool Order, khaoz_worldstore_change_cause Cause)
    {
        internal Delta After(Delta earlier) => new(Serial, Source || earlier.Source, Order || earlier.Order,
            earlier.Cause == KHAOZ_WORLDSTORE_EDIT ? KHAOZ_WORLDSTORE_EDIT : Cause);
    }

    private readonly TileWorldDocument _document;
    private readonly Dictionary<RegionCoord, Observation> _observed = [];
    private readonly Dictionary<RegionCoord, Delta> _pending = [];
    private readonly Dictionary<RegionCoord, Delta> _outstanding = [];
    private RegionCoord[] _residentOrder;
    private RegionCoord[] _sourceOrder;
    private ulong _serial;

    internal TileResidencyJournal(TileWorldDocument document)
    {
        _document = document;
        _residentOrder = document.Regions.Keys.ToArray();
        _sourceOrder = document.UnloadedRegionHashes.Keys.ToArray();
        foreach (var key in _residentOrder)
            Record(key, document.Source?.IsKnown(key) == true && document.GetRegion(key)?.Dirty == false
                ? TileTransition.Attach : TileTransition.Create);
        foreach (var key in _sourceOrder)
            Record(key, TileTransition.Unload);
    }

    internal void Record(RegionCoord key, TileTransition transition)
    {
        _observed.TryGetValue(key, out var old);
        var body = _document.GetRegion(key);
        bool unloaded = _document.UnloadedRegionHashes.TryGetValue(key, out var hash);
        if (transition == TileTransition.Compare && old.Same(body, unloaded, hash)) return;

        if (body is null && !unloaded) _observed.Remove(key);
        else _observed[key] = new(body, Observation.Freeze(body), unloaded, hash);
        bool order = (old.Body is null) != (body is null);
        bool source = old.Unloaded || unloaded || transition == TileTransition.Delete ||
            (transition is TileTransition.Attach or TileTransition.Create && _document.Source?.IsKnown(key) == true);
        var cause = transition is TileTransition.Attach or TileTransition.Unload or TileTransition.Detach
            ? KHAOZ_WORLDSTORE_RESIDENCY : KHAOZ_WORLDSTORE_EDIT;
        Add(key, new(checked(++_serial), source, order, cause));
    }

    internal void RecordSaved(List<TileRegion> written)
    {
        foreach (var region in written) Record(region.Coord, TileTransition.Compare);
    }

    private void Add(RegionCoord key, Delta next) =>
        _pending[key] = _pending.TryGetValue(key, out var earlier) ? next.After(earlier) : next;

    internal TileJournalBatch Capture(in TileReadScope scope)
    {
        if (!scope.IsValid) throw new ArgumentException("Inconsistent tile read scope.", nameof(scope));

        // A new capture before adoption abandons the previous attempt. Its edits still take precedence.
        foreach (var (key, earlier) in _outstanding)
            _pending[key] = _pending.TryGetValue(key, out var next) ? next.After(earlier) : earlier;
        _outstanding.Clear();
        CompareCurrent(scope);

        bool publishOrder = scope.AllResidents;
        foreach (var (key, delta) in _pending)
        {
            if (Covered(key, delta, scope)) continue;
            publishOrder = false;
            break;
        }
        var entries = ImmutableArray.CreateBuilder<TileJournalEntry>();
        foreach (var (key, delta) in _pending)
        {
            if ((delta.Order && !publishOrder) || !Covered(key, delta, scope)) continue;
            _observed.TryGetValue(key, out var state);
            var source = !delta.Source ? Keep : state.Unloaded ? Replace : Clear;
            entries.Add(new(key, delta.Serial, state.Body is null ? Clear : Replace, source, delta.Cause));
            _outstanding.Add(key, delta);
        }
        foreach (var key in _outstanding.Keys) _pending.Remove(key);
        return new(entries.ToImmutable()) { HasOmissions = _pending.Count != 0 };
    }

    private bool Covered(RegionCoord key, Delta delta, in TileReadScope scope)
    {
        if (delta.Source && !scope.Header) return false;
        if (!scope.AllResidents && !scope.Keys.AsSpan().Contains(key)) return false;
        if (!_observed.TryGetValue(key, out var state) || state.Body is not { } body) return true;
        return scope.Objects && scope.Markers && scope.Layers == TileRegionRows.AllLayers &&
            (scope.Plane < 0 || (scope.Plane == 0 && body.Planes.Length == 1)) &&
            body.Coord == key && Array.TrueForAll(body.Planes, static plane => plane is not null);
    }

    private void CompareCurrent(in TileReadScope scope)
    {
        var residents = _document.Regions.Keys.ToArray();
        var sources = _document.UnloadedRegionHashes.Keys.ToArray();
        foreach (var key in _observed.Keys.ToArray())
            if (!_document.Regions.ContainsKey(key) && !_document.UnloadedRegionHashes.ContainsKey(key))
                Record(key, TileTransition.Delete);

        foreach (var key in residents)
            if (scope.AllResidents || !_observed.ContainsKey(key)) Record(key, TileTransition.Compare);
        foreach (var key in scope.Keys.AsSpan()) Record(key, TileTransition.Compare);
        foreach (var key in sources) Record(key, TileTransition.Compare);
        CompareOrder(_residentOrder, residents, source: false);
        CompareOrder(_sourceOrder, sources, source: true);
        _residentOrder = residents;
        _sourceOrder = sources;
    }

    private void CompareOrder(RegionCoord[] before, RegionCoord[] after, bool source)
    {
        if (before.AsSpan().SequenceEqual(after)) return;
        bool Stable(RegionCoord key) =>
            !_pending.TryGetValue(key, out var change) || !(source ? change.Source : change.Order);
        var prior = before.Where(Stable).ToArray();
        var current = after.Where(Stable).ToArray();
        for (int i = 0; i < current.Length; i++)
            if (i >= prior.Length || prior[i] != current[i])
                Add(current[i], new(checked(++_serial), source, !source, KHAOZ_WORLDSTORE_EDIT));
    }

    internal ulong Revision => Volatile.Read(ref _serial);

    internal ulong PendingSerialForTests(RegionCoord key) =>
        _pending.TryGetValue(key, out var next) ? next.Serial :
        _outstanding.TryGetValue(key, out var captured) ? captured.Serial : 0;

    internal void Acknowledge(ReadOnlySpan<TileJournalPair> included)
    {
        foreach (var pair in included)
            if (_outstanding.TryGetValue(pair.Key, out var entry) && entry.Serial == pair.Serial)
                _outstanding.Remove(pair.Key);
    }
}
