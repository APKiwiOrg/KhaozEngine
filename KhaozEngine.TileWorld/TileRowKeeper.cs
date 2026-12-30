using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

/// <summary>Owns one region list and records its first change after each mark.</summary>
internal abstract class TileRowKeeper<T> : ITileListKeeper<T> where T : class
{
    private TileNativeBlock? _rows;
    private object? _stepMark;
    private int _first = int.MaxValue, _end;

    private protected TileRowKeeper(TileRegion region) => (Region, List) = (region, new(this));

    internal TileRegion Region { get; }
    internal TileList<T> List { get; }
    internal bool IsMarked { get; private set; }
    internal ulong Token => _rows?.Token ?? 0;

    internal void Mark() => IsMarked = true;

    internal void LoadMarked(TileNativeBlock? rows, ReadOnlySpan<T> items)
    {
        if (IsMarked || List.Count != 0)
            throw new InvalidOperationException("Loaded tile rows require a fresh list.");
        List.AddItems(items);
        _rows = rows?.MarkShared().Borrow();
        Mark();
    }

    public void Changed() => Changed(0, List.Count);

    public void Changed(int first, int end)
    {
        if (this is TileObjectRows) Region.World?.ObjectIndexMayBeStale();
        var items = List.Items;
        for (int i = first; i < end; i++) SetSlot(items[i], i);
        Invalidate(first, end);
    }

    internal void ChangedAt(int slot) => Invalidate(slot, slot + 1);

    public virtual void Calling(bool entered) { }

    private protected virtual void Wrote() { }

    private void Invalidate(int first, int end)
    {
        Wrote();
        _first = Math.Min(_first, first);
        _end = Math.Max(_end, end);
        if (!IsMarked) return;
        IsMarked = false;
        _rows?.Return();
        _rows = null;
        Region.Touch();
    }

    /// <summary>Lends the packed rows and marks the list once the block is ready. A returned block ends with the next write.</summary>
    internal TileNativeBlock? Lend(TileRowWriter writer)
    {
        // Several threads may pack at once. A block that loses its place here is left to the garbage collector.
        var rows = _rows;
        if (rows is null && List.Count > 0) _rows = rows = Write(writer).MarkShared();
        IsMarked = true;
        return rows?.Borrow();
    }

    /// <summary>Marks the list and tells whether it still stands as it was packed into this block, or is empty without one.</summary>
    internal bool MarkAndCompare(TileNativeBlock? rows)
    {
        IsMarked = true;
        return ReferenceEquals(_rows, rows) && (rows is not null || List.Count == 0);
    }

    public void Take(ReadOnlySpan<T> items)
    {
        HashSet<T>? batch = items.Length > 1 ? new(items.Length, ReferenceEqualityComparer.Instance) : null;
        foreach (var item in items)
        {
            ArgumentNullException.ThrowIfNull(item);
            if (GetPlace(item) is { } place) throw AlreadyPlaced(item, place.Region.Coord);
            if (batch?.Add(item) == false) throw AlreadyPlaced(item, Region.Coord);
        }
        foreach (var item in items) Place(item);
    }

    public virtual void BeforeWrite() => Region.BeforeWrite();

    public void BeforeRelease(T item) => Region.World?.NoteLeaving(item);

    public void TakeFresh(ReadOnlySpan<T> items)
    {
        foreach (var item in items) Place(item);
    }

    internal bool KeptStepMark(object mark) => _first == int.MaxValue && ReferenceEquals(_stepMark, mark);

    internal TileListMark<T, TValue> MarkForStep<TValue>(Func<T, TValue> capture) where TValue : class
    {
        var mark = _stepMark as TileListMark<T, TValue>;
        if (mark is not null && _first == int.MaxValue) return mark;
        var result = new TileListMark<T, TValue>(List.Items, capture, mark, _first, _end) { Rows = _rows?.Borrow() };
        IsMarked = true;
        _stepMark = result;
        (_first, _end) = (int.MaxValue, 0);
        return result;
    }

    internal void ClearForRollback()
    {
        foreach (var item in List.Items) Release(item);
        List.PutBack([]);
        Replace(null);
        _stepMark = null;
    }

    internal void PutBack(T item)
    {
        Place(item);
        SetSlot(item, List.Count);
        List.AddForRollback(item);
    }

    internal void PutBackBlock(TileNativeBlock? block)
    {
        Replace(block);
        IsMarked = true;
    }

    private void Replace(TileNativeBlock? rows)
    {
        var old = _rows;
        _rows = rows?.Borrow();
        old?.Return();
    }

    private protected abstract TileRowKeeper<T>? GetPlace(T item);
    private protected abstract TileNativeBlock Write(TileRowWriter writer);
    private protected abstract TileWorldException AlreadyPlaced(T item, RegionCoord region);
    private protected abstract void Place(T item);
    private protected abstract void SetSlot(T item, int slot);
    public abstract void Release(T item);
}

internal sealed class TileObjectRows(TileRegion region) : TileRowKeeper<TileObject>(region)
{
    private protected override TileNativeBlock Write(TileRowWriter writer) => writer.Write(List.Items);
    private protected override TileObjectRows? GetPlace(TileObject item) => item.Place;
    private protected override TileWorldException AlreadyPlaced(TileObject item, RegionCoord region) =>
        new(TileWorldRefusal.ObjectAlreadyPlaced, "The object is already placed. Use Copy() for a second placement.")
        { ObjectId = item.Id, Region = region };
    private protected override void Place(TileObject item) => item.Place = this;
    private protected override void SetSlot(TileObject item, int slot) => item.Slot = slot;
    public override void Release(TileObject item) => item.Place = null;
}

internal sealed class TileMarkerRows(TileRegion region) : TileRowKeeper<TileMarker>(region)
{
    [ThreadStatic]
    private static int _calling;

    /// <summary>True while a marker list of this thread runs code of the caller.</summary>
    internal static bool AnyCalling => _calling != 0;

    public override void Calling(bool entered) => _calling += entered ? 1 : -1;

    public override void BeforeWrite()
    {
        // The step makes room for the way back first. A region noted without it would take the room of another.
        base.BeforeWrite();
        Wrote();
    }

    private protected override void Wrote() => Region.World?.MarkerDirectory.Stale(Region.Coord);

    private protected override TileNativeBlock Write(TileRowWriter writer) => writer.Write(List.Items);
    private protected override TileMarkerRows? GetPlace(TileMarker item) => item.Place;
    private protected override TileWorldException AlreadyPlaced(TileMarker item, RegionCoord region) =>
        new(TileWorldRefusal.MarkerAlreadyPlaced, "The marker is already placed. Use Copy() for a second placement.")
        { MarkerName = item.Name, Region = region };
    private protected override void Place(TileMarker item) => item.Place = this;
    private protected override void SetSlot(TileMarker item, int slot) => item.Slot = slot;
    public override void Release(TileMarker item) => item.Place = null;
}
