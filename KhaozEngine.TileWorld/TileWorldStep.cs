using System;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.TileWorld;

/// <summary>Work on a world that is kept as a whole or taken back as a whole.</summary>
internal sealed class TileWorldStep : IDisposable
{
    private readonly TileWorldDocument _document;
    private readonly TileWorldStep? _parent;
    private readonly TileWorldStart _start;
    private readonly int _indexPlace;
    private Dictionary<TileRegion, TileRegionJoin>? _joined;
    private TileRegionStart? _first;
    private Dictionary<TileRegion, TileRegionStart>? _others;
    private TileRollbackItems _items = TileRollbackItems.Originals;
    private bool _kept, _disposed;

    internal static TileWorldStep Begin(TileWorldDocument document) => new(document);

    private TileWorldStep(TileWorldDocument document)
    {
        _document = document;
        _parent = document.Step;
        _start = document.MarkForStep();
        _indexPlace = document.BeginObjectIndexNotes();
        document.BeginRegionChangeNotes();
        document.SetStep(this);
    }

    internal object? Context { get; set; }

    internal bool IsUntouched => _start.At == _document.Now && _start.DirtyWrites == _document.DirtyWrites;

    /// <summary>How many regions of the world this step or a step around it may have to put back.</summary>
    internal int NotedRegions => _parent?.NotedRegions ?? (_first is null ? 0 : 1) + (_others?.Count ?? 0) + (_joined?.Count ?? 0);

    internal void NoteWriting(TileRegion region)
    {
        if (Previous(region) is not null) return;
        _parent?.NoteWriting(region);
        if (region.Markers.Count != 0) _document.MarkerDirectory.Reserve(checked(NotedRegions + 1));
        var start = region.CaptureStart();
        if (_first is null) _first = start;
        else (_others ??= []).Add(region, start);
    }

    private IEnumerable<TileRegionStart> StartsInArrivalOrder()
    {
        if (_first is not { } first) yield break;
        if (_others is null)
        {
            yield return first;
            yield break;
        }
        foreach (var start in _others.Values.Append(first).OrderBy(static start => start.JoinedAt))
            yield return start;
    }

    internal void NoteJoining(TileRegion region, TileArrival arrival) => ReserveJoin(region.CaptureStart(), arrival, new());

    private void ReserveJoin(TileRegionStart start, TileArrival arrival, object stamp)
    {
        var region = start.Region;
        if (Previous(region) is not null)
        {
            _parent?.ReserveJoin(start, arrival, stamp);
            return;
        }
        var joined = _joined ??= [];
        joined.EnsureCapacity(checked(joined.Count + 1));
        var mark = _items.ExcludeReturning(start.Mark);
        _parent?.ReserveJoin(start, arrival, stamp);
        joined.Add(region, new(start with { Mark = mark }, arrival, stamp));
    }

    internal void NoteLeaving(TileRegion region, object thing)
    {
        for (var step = this; step is not null; step = step._parent)
        {
            if (step.Previous(region) is not { } start) continue;
            if (step._items == TileRollbackItems.Originals) step._items = new(step.Owns);
            step._items.Reserve(start.Mark, thing, ReferenceEquals(region, thing));
        }
    }

    private bool Owns(TileRegion region) => region.World == _document || (region.World is null && Previous(region) is not null);

    private TileRegionStart? Previous(TileRegion region)
    {
        if (_first is { } first && ReferenceEquals(first.Region, region)) return first;
        if (_others?.TryGetValue(region, out var start) == true) return start;
        return _joined is not null && _joined.TryGetValue(region, out var joined) ? joined.Start : null;
    }

    internal TileWorldChange Record() => TileChangeRecorder.Record(_document, _start, StartsInArrivalOrder(), _joined);

    internal void Keep() => _kept = true;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _document.SetStep(_parent);
        if (!_kept) PutBack();
        _document.EndRegionChangeNotes();
        _document.EndObjectIndexNotes();
        Context = null;
    }

    private void PutBack()
    {
        _items.ChooseReplacements();

        if (_joined is not null)
            foreach (var (_, join) in _joined) Release(join.Start);
        if (_first is { } first) Release(first);
        if (_others is not null)
            foreach (var (_, start) in _others) Release(start);
        if (_joined is not null)
            foreach (var (_, join) in _joined) Restore(join.Start, null);
        if (_first is { } original) Restore(original, _document);
        if (_others is not null)
            foreach (var (_, start) in _others) Restore(start, _document);
        _document.PutBack(_start, _indexPlace);
        // The table comes first. A thread that looks a marker up too early would drop the names of a deleted region.
        // All of them are forgotten before one is noted, because room was made only for those that had markers.
        var markers = _document.MarkerDirectory;
        if (_joined is not null)
            foreach (var (region, _) in _joined) markers.Forget(region.Coord);
        if (_first is { } written) markers.Forget(written.Region.Coord);
        if (_others is not null)
            foreach (var (region, _) in _others) markers.Forget(region.Coord);
        if (_first is { Region.Markers.Count: > 0 } marked) markers.Stale(marked.Region.Coord);
        if (_others is not null)
            foreach (var (region, _) in _others)
                if (region.Markers.Count != 0) markers.Stale(region.Coord);
        if (_joined is not null)
            foreach (var (region, join) in _joined)
                for (var step = _parent; step is not null; step = step._parent)
                    if (step._joined?.TryGetValue(region, out var parentJoin) == true && parentJoin.Stamp == join.Stamp)
                        step._joined.Remove(region);
    }

    private static void Release(TileRegionStart start)
    {
        if (start.Region.NeedsRollback(start)) start.Region.ReleasePlacements(start.Mark);
    }

    private void Restore(TileRegionStart start, TileWorldDocument? world)
    {
        var region = start.Region;
        if (region.NeedsRollback(start)) region.PutBack(start.Mark, _items);
        region.PutBackTimes(start, world);
    }
}

internal readonly record struct TileRegionJoin(TileRegionStart Start, TileArrival Arrival, object Stamp);
