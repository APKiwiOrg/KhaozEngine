using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

/// <summary>Owns one region list and records its first change after each mark.</summary>
internal abstract class TileRowKeeper<T> : ITileListKeeper<T> where T : class
{
    private TileNativeBlock? _rows;
    private object? _stepMark;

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
        _rows = rows?.MarkShared();
        Mark();
    }

    public void Changed()
    {
        _stepMark = null;
        if (!IsMarked) return;
        IsMarked = false;
        _rows = null;
        Region.Touch();
    }

    /// <summary>Holds the packed rows and marks the list once the block is ready.</summary>
    internal TileNativeBlock? Lend(TileRowWriter writer)
    {
        if (_rows is null && List.Count > 0) _rows = Write(writer).MarkShared();
        IsMarked = true;
        return _rows;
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

    public void BeforeRelease(T item) => Region.World?.NoteLeaving(item);

    internal bool KeptStepMark(object mark) => ReferenceEquals(_stepMark, mark);

    internal TileListMark<T, TValue> MarkForStep<TValue>(Func<T, TValue> capture) where TValue : class
    {
        if (_stepMark is TileListMark<T, TValue> mark) return mark;
        T[] items = List.ToArray();
        var values = new TValue[items.Length];
        for (int i = 0; i < items.Length; i++) values[i] = capture(items[i]);
        IsMarked = true;
        var result = new TileListMark<T, TValue>(items, values) { Rows = _rows };
        _stepMark = result;
        return result;
    }

    internal void ClearForRollback()
    {
        foreach (var item in List.Items) Release(item);
        List.PutBack([]);
        _stepMark = null;
    }

    internal void PutBack(T item)
    {
        Place(item);
        List.AddForRollback(item);
    }

    internal void PutBackBlock(TileNativeBlock? block)
    {
        _rows = block;
        IsMarked = true;
    }

    private protected abstract TileRowKeeper<T>? GetPlace(T item);
    private protected abstract TileNativeBlock Write(TileRowWriter writer);
    private protected abstract TileWorldException AlreadyPlaced(T item, RegionCoord region);
    private protected abstract void Place(T item);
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
    public override void Release(TileObject item) => item.Place = null;
}

internal sealed class TileMarkerRows(TileRegion region) : TileRowKeeper<TileMarker>(region)
{
    private protected override TileNativeBlock Write(TileRowWriter writer) => writer.Write(List.Items);
    private protected override TileMarkerRows? GetPlace(TileMarker item) => item.Place;
    private protected override TileWorldException AlreadyPlaced(TileMarker item, RegionCoord region) =>
        new(TileWorldRefusal.MarkerAlreadyPlaced, "The marker is already placed. Use Copy() for a second placement.")
        { MarkerName = item.Name, Region = region };
    private protected override void Place(TileMarker item) => item.Place = this;
    public override void Release(TileMarker item) => item.Place = null;
}
