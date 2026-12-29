using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

/// <summary>Work on a world that is kept as a whole or taken back as a whole.</summary>
internal sealed class TileWorldStep : IDisposable
{
    private readonly TileWorldDocument _document;
    private readonly TileWorldStep? _parent;
    private readonly TileWorldStart _start;
    private readonly int _indexPlace;
    private Dictionary<TileRegion, TileRegionJoin>? _joined;
    private TileRollbackItems _items = TileRollbackItems.Originals;
    private bool _kept, _disposed;

    internal static TileWorldStep Begin(TileWorldDocument document) => new(document);

    private TileWorldStep(TileWorldDocument document)
    {
        _document = document;
        _parent = document.Step;
        _start = document.MarkForStep();
        _indexPlace = document.BeginObjectIndexNotes();
        document.SetStep(this);
    }

    internal object? Context { get; set; }

    internal bool IsUntouched => _start.At == _document.Now && _start.DirtyWrites == _document.DirtyWrites;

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
        if ((uint)region.Slot < (uint)_start.Starts.Length)
        {
            var candidate = _start.Starts[region.Slot];
            if (ReferenceEquals(candidate.Region, region)) return candidate;
        }
        foreach (var start in _start.Starts)
            if (ReferenceEquals(start.Region, region)) return start;
        return _joined is not null && _joined.TryGetValue(region, out var joined) ? joined.Start : null;
    }

    internal TileWorldChange Record() => TileChangeRecorder.Record(_document, _start, _joined);

    internal void Keep() => _kept = true;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _document.SetStep(_parent);
        if (!_kept) PutBack();
        _document.EndObjectIndexNotes();
        Context = null;
    }

    private void PutBack()
    {
        _items.ChooseReplacements();

        if (_joined is not null)
            foreach (var join in _joined.Values) Release(join.Start);
        foreach (var start in _start.Starts) Release(start);
        if (_joined is not null)
            foreach (var join in _joined.Values) Restore(join.Start, null);
        foreach (var start in _start.Starts) Restore(start, _document);
        _document.PutBack(_start, _indexPlace);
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
        if (world is null) region.Slot = -1;
    }
}

internal readonly record struct TileRegionJoin(TileRegionStart Start, TileArrival Arrival, object Stamp);
