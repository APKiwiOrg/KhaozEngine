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
    internal readonly record struct Observation(TileRegionImage.Observation? Body, bool Unloaded, string? Hash)
    {
        internal bool Same(TileRegion? body, bool unloaded, string? hash) =>
            Unloaded == unloaded && Hash == hash &&
            (body is null ? Body is null : Body?.Matches(body) == true);
    }

    internal readonly record struct Delta(ulong Serial, bool Source, bool Order, khaoz_worldstore_change_cause Cause)
    {
        internal Delta After(Delta earlier) => new(Serial, Source || earlier.Source, Order || earlier.Order,
            earlier.Cause == KHAOZ_WORLDSTORE_EDIT ? KHAOZ_WORLDSTORE_EDIT : Cause);
    }

    private readonly TileWorldDocument _document;
    private TileLiveIndex _baseline = TileLiveIndex.Empty;
    private Dictionary<RegionCoord, Observation> _observed = [];
    private Dictionary<RegionCoord, Delta> _pending = [];
    private Dictionary<RegionCoord, Delta>? _outstanding;
    private RegionCoord[]? _residentOrder;
    private RegionCoord[]? _sourceOrder;
    private khaoz_worldstore_change_cause? _orderCause, _capturedOrderCause;
    private ulong _serial;
    private bool _failAdoption;

    internal TileResidencyJournal(TileWorldDocument document, TileLiveIndex? initial = null)
    {
        _document = document;
        _residentOrder = document.Regions.Keys.ToArray();
        _sourceOrder = document.UnloadedRegionHashes.Keys.ToArray();
        foreach (var key in _residentOrder)
            Record(key, document.Source?.IsKnown(key) == true && document.GetRegion(key)?.Dirty == false
                ? TileTransition.Attach : TileTransition.Create, initial);
        foreach (var key in _sourceOrder)
            Record(key, TileTransition.Unload);
    }

    private Observation Previous(RegionCoord key)
    {
        if (_observed.TryGetValue(key, out var change)) return change;
        bool unloaded = _baseline.TryGetSource(key, out var hash);
        return new(_baseline.Region(key)?.Baseline, unloaded, hash);
    }

    internal void Record(RegionCoord key, TileTransition transition) => Record(key, transition, null);

    internal void ReserveRecord(RegionCoord key, int records)
    {
        _ = checked(_serial + (ulong)records);
        if (!_observed.ContainsKey(key)) _observed.EnsureCapacity(checked(_observed.Count + 1));
        if (!_pending.ContainsKey(key)) _pending.EnsureCapacity(checked(_pending.Count + 1));
    }

    internal TileRegionImage.Observation PrepareJoin(TileRegion region)
    {
        ReserveRecord(region.Coord, 1);
        return TileRegionImage.Observation.Freeze(region);
    }

    internal void RecordJoin(RegionCoord key, TileTransition transition, TileRegionImage.Observation observation) =>
        Record(key, transition, null, observation);

    private void Record(RegionCoord key, TileTransition transition, TileLiveIndex? captured,
        TileRegionImage.Observation? prepared = null)
    {
        var old = Previous(key);
        var body = _document.GetRegion(key);
        bool unloaded = _document.UnloadedRegionHashes.TryGetValue(key, out var hash);
        if (transition == TileTransition.Compare && old.Same(body, unloaded, hash)) return;

        var snapshot = body is null ? null : prepared ?? captured?.Region(key)?.Baseline ?? TileRegionImage.Observation.Freeze(body);
        _observed[key] = new(snapshot, unloaded, hash);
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

    private void Add(RegionCoord key, Delta next)
    {
        if (next.Order) _orderCause = Net(_orderCause, next.Cause);
        _pending[key] = _pending.TryGetValue(key, out var earlier) ? next.After(earlier) : next;
    }

    private static khaoz_worldstore_change_cause? Net(khaoz_worldstore_change_cause? earlier,
        khaoz_worldstore_change_cause? later) =>
        earlier == KHAOZ_WORLDSTORE_EDIT || later == KHAOZ_WORLDSTORE_EDIT ? KHAOZ_WORLDSTORE_EDIT : earlier ?? later;

    internal TileJournalBatch Capture(in TileReadScope scope) =>
        CaptureImage(TileLiveImage.Capture(_document, null, scope));

    internal TileJournalBatch CaptureImage(TileLiveImage image)
    {
        var scope = image.ScopeFor(_document);
        // A new capture before adoption abandons the previous attempt. Its edits still take precedence.
        if (_outstanding is not null)
            foreach (var (key, earlier) in _outstanding)
                _pending[key] = _pending.TryGetValue(key, out var next) ? next.After(earlier) : earlier;
        _outstanding = null;
        _orderCause = Net(_capturedOrderCause, _orderCause);
        _capturedOrderCause = null;
        CompareCurrent(scope, image.Index);

        bool publishOrder = scope.AllResidents;
        foreach (var (key, delta) in _pending)
        {
            if (Covered(delta, image.Index.Region(key), scope)) continue;
            publishOrder = false;
            break;
        }
        var entries = ImmutableArray.CreateBuilder<TileJournalEntry>();
        var projections = ImmutableArray.CreateBuilder<TilePatchAction>();
        var remaining = new Dictionary<RegionCoord, Delta>();
        var outstanding = new Dictionary<RegionCoord, Delta>();
        foreach (var (key, delta) in _pending)
        {
            var state = Previous(key);
            var source = !delta.Source ? Keep : state.Unloaded ? Replace : Clear;
            var entry = new TileJournalEntry(key, delta.Serial, state.Body is null ? Clear : Replace, source, delta.Cause);
            if ((delta.Order && !publishOrder) || !Covered(delta, image.Index.Region(key), scope))
            {
                // Staging a selected row does not prove global order or the rest of its body.
                if (image.Index.Region(key) is not null || (scope.Header && state.Unloaded))
                    projections.Add(entry.Action);
                remaining.Add(key, delta);
                continue;
            }
            entries.Add(entry);
            outstanding.Add(key, delta);
        }
        foreach (var region in image.Regions)
            if (!_pending.ContainsKey(region.Coord)) projections.Add(TilePatchAction.Compare(region));
        foreach (var key in image.Index.SourceKeys)
            if (!_pending.ContainsKey(key) && image.Index.Region(key) is null)
                projections.Add(TilePatchAction.Compare(key));

        var batch = new TileJournalBatch(entries.ToImmutable())
        {
            Projections = projections.ToImmutable(), HasOmissions = remaining.Count != 0,
            // Only residency transitions make an order change a residency change. Any other difference is an edit.
            OrderCause = publishOrder ? _orderCause ?? KHAOZ_WORLDSTORE_EDIT : null,
        };
        if (publishOrder) (_capturedOrderCause, _orderCause) = (_orderCause, null);
        _pending = remaining;
        _outstanding = outstanding.Count == 0 ? null : outstanding;
        return batch;
    }

    private static bool Covered(Delta delta, TileRegionImage? row, in TileReadScope scope) =>
        (!delta.Source || scope.Header) && (scope.AllResidents || row is not null) &&
        row is not { Present: true, Complete: false };

    private void CompareCurrent(in TileReadScope scope, TileLiveIndex captured)
    {
        var residents = _document.Regions.Keys.ToArray();
        var sources = _document.UnloadedRegionHashes.Keys.ToArray();
        var priorResidents = _residentOrder ?? _baseline.RegionKeys.ToArray();
        var priorSources = _sourceOrder ?? _baseline.SourceKeys.ToArray();
        foreach (var key in priorResidents.Concat(priorSources).Concat(_observed.Keys).ToArray())
            if (!_document.Regions.ContainsKey(key) && !_document.UnloadedRegionHashes.ContainsKey(key) &&
                Previous(key) != default)
                Record(key, TileTransition.Delete);

        foreach (var key in residents)
            if (scope.AllResidents || Previous(key).Body is null)
                Record(key, TileTransition.Compare, captured);
        foreach (var key in scope.Keys.AsSpan()) Record(key, TileTransition.Compare, captured);
        foreach (var key in sources) Record(key, TileTransition.Compare, captured);
        CompareOrder(priorResidents, residents, source: false);
        CompareOrder(priorSources, sources, source: true);
        // A later reorder must be judged against what was last seen, including keys whose load is still pending.
        if (!priorResidents.AsSpan().SequenceEqual(residents)) _residentOrder = residents;
        if (!priorSources.AsSpan().SequenceEqual(sources)) _sourceOrder = sources;
    }

    internal readonly record struct Adoption(TileLiveIndex Baseline, Dictionary<RegionCoord, Observation> Observed,
        Dictionary<RegionCoord, Delta>? Outstanding, RegionCoord[]? ResidentOrder, RegionCoord[]? SourceOrder,
        bool CoversOrder);

    // Everything that can fail runs here, before the caller gives up its pending commit. Install only assigns.
    internal Adoption Prepare(TileLiveImage adopted, ReadOnlySpan<TileJournalPair> included)
    {
        var scope = adopted.ScopeFor(_document);
        bool fail = _failAdoption;
        _failAdoption = false;
        Dictionary<RegionCoord, Delta>? outstanding = null;
        if (_outstanding is not null)
        {
            outstanding = new(_outstanding);
            foreach (var pair in included)
                if (outstanding.TryGetValue(pair.Key, out var entry) && entry.Serial == pair.Serial)
                    outstanding.Remove(pair.Key);
            if (outstanding.Count == 0) outstanding = null;
        }
        var kept = new Dictionary<RegionCoord, Observation>(fail ? -1 : 0);
        foreach (var key in _baseline.RegionKeys.Concat(_baseline.SourceKeys).Concat(_observed.Keys))
        {
            var known = Previous(key);
            bool newer = _observed.ContainsKey(key) &&
                (_pending.ContainsKey(key) || outstanding?.ContainsKey(key) == true);
            if (newer || (known != default && !Replaces(adopted.Index.Region(key), known, scope))) kept[key] = known;
        }
        return new(adopted.Index, kept, outstanding,
            scope.AllResidents ? null : _residentOrder ?? _baseline.RegionKeys.ToArray(),
            scope.Header ? null : _sourceOrder ?? _baseline.SourceKeys.ToArray(), scope.AllResidents);
    }

    // Only an adopted image becomes the baseline, so a refused patch leaves no second index behind.
    internal void Install(in Adoption prepared)
    {
        _outstanding = prepared.Outstanding;
        if (prepared.CoversOrder) _capturedOrderCause = null;
        _observed = prepared.Observed;
        _residentOrder = prepared.ResidentOrder;
        _sourceOrder = prepared.SourceOrder;
        _baseline = prepared.Baseline;
    }

    private static bool Replaces(TileRegionImage? row, Observation known, in TileReadScope scope) =>
        (scope.Header || !known.Unloaded) && (known.Body is null ||
            (row is null ? scope.AllResidents : row.Baseline is not null || !row.Present));

    private void CompareOrder(RegionCoord[] before, RegionCoord[] after, bool source)
    {
        if (before.AsSpan().SequenceEqual(after)) return;
        // Keys that entered or left shift positions without reordering anything. Their own records carry the cause.
        var retained = new HashSet<RegionCoord>(before);
        retained.IntersectWith(after);
        var prior = before.Where(retained.Contains).ToArray();
        var current = after.Where(retained.Contains).ToArray();
        for (int i = 0; i < current.Length; i++)
        {
            if (prior[i] == current[i]) continue;
            // A key already awaiting coverage keeps its own cause. The reorder edits the order, not that region.
            if (!source) _orderCause = KHAOZ_WORLDSTORE_EDIT;
            if (!_pending.TryGetValue(current[i], out var change) || !(source ? change.Source : change.Order))
                Add(current[i], new(checked(++_serial), source, !source, KHAOZ_WORLDSTORE_EDIT));
        }
    }

    internal ulong Revision => Volatile.Read(ref _serial);

    internal (int Observations, int OrderKeys) RetainedForTests =>
        (_observed.Count, (_residentOrder?.Length ?? 0) + (_sourceOrder?.Length ?? 0));

    internal bool SharesBaselineForTests(TileLiveImage image) => _baseline == image.Index;

    internal void FailNextAdoptionForTests() => _failAdoption = true;

    internal ulong PendingSerialForTests(RegionCoord key) =>
        _pending.TryGetValue(key, out var next) ? next.Serial :
        _outstanding?.TryGetValue(key, out var captured) == true ? captured.Serial : 0;

    internal void Acknowledge(TileLiveImage adopted, ReadOnlySpan<TileJournalPair> included) =>
        Install(Prepare(adopted, included));
}
