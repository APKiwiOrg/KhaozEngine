using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

internal sealed class TileRollbackItems(Func<TileRegion, bool> owns)
{
    private sealed class Replacement(object item)
    {
        internal readonly object Item = item;
        internal bool Use;
    }

    internal static TileRollbackItems Originals { get; } = new(static _ => true);

    private readonly Dictionary<object, Replacement> _replacements = new(ReferenceEqualityComparer.Instance);
    private Dictionary<TileRegionMark, Dictionary<object, TileTagValues?>>? _rowReservations;
    [ThreadStatic]
    private static int _failLayerReservation;

    internal static void FailLayerReservationForTests(int attempt) => _failLayerReservation = attempt;

    internal void Reserve(TileRegionMark mark, object thing, bool wholeRegion)
    {
        if (thing is TileObject or TileMarker or TileList<string>)
        {
            ReserveRow(mark, thing);
            return;
        }
        foreach (var plane in mark.Planes)
        {
            bool wholePlane = wholeRegion || ReferenceEquals(thing, plane.Plane);
            if (wholePlane && !_replacements.ContainsKey(plane.Plane))
                _replacements.Add(plane.Plane, new(new TilePlaneData()));
            for (int i = 0; i < plane.Layers.Length; i++)
            {
                if (plane.Layers[i] is not { } layer || (!wholePlane && !ReferenceEquals(thing, layer))) continue;
                if (!_replacements.ContainsKey(layer))
                {
                    if (_failLayerReservation > 0 && --_failLayerReservation == 0) throw new OutOfMemoryException();
                    var block = plane.Blocks[i]!;
                    object copy = layer switch
                    {
                        TileLayer<short> => TileLayer<short>.FromShared(block),
                        TileLayer<ushort> => TileLayer<ushort>.FromShared(block),
                        _ => TileLayer<byte>.FromShared(block),
                    };
                    _replacements.Add(layer, new(copy));
                }
            }
        }
        if (!wholeRegion) return;
        for (int i = 0; i < mark.Objects.Items.Length; i++)
            ReserveRow(mark.Objects.Items[i], mark.Objects.Values[i].Tags);
        for (int i = 0; i < mark.Markers.Items.Length; i++)
            ReserveRow(mark.Markers.Items[i], mark.Markers.Values[i].Tags);
    }

    private void ReserveRow(TileRegionMark mark, object thing)
    {
        _rowReservations ??= [];
        if (!_rowReservations.TryGetValue(mark, out var rows))
        {
            rows = new(mark.Objects.Items.Length + mark.Markers.Items.Length, ReferenceEqualityComparer.Instance);
            for (int i = 0; i < mark.Objects.Items.Length; i++)
                IndexRow(rows, mark.Objects.Items[i], mark.Objects.Values[i].Tags);
            for (int i = 0; i < mark.Markers.Items.Length; i++)
                IndexRow(rows, mark.Markers.Items[i], mark.Markers.Values[i].Tags);
            _rowReservations.Add(mark, rows);
        }
        if (rows.TryGetValue(thing, out var tags)) ReserveRow(thing, tags);
    }

    private static void IndexRow(Dictionary<object, TileTagValues?> rows, object item, TileTagValues? tags)
    {
        rows.Add(item, tags);
        if (tags is not null) rows.Add(tags.List, tags);
    }

    private void ReserveRow(object item, TileTagValues? tags)
    {
        if (item is not TileList<string> && !_replacements.ContainsKey(item))
            _replacements.Add(item, new(item is TileObject ? new TileObject() : new TileMarker()));
        if (tags is not null && !_replacements.ContainsKey(tags.List))
            _replacements.Add(tags.List, new(TileList<string>.Of(tags.Items)));
    }

    internal TileRegionMark ExcludeReturning(TileRegionMark mark)
    {
        if (_replacements.Count == 0) return mark;
        var planes = new TilePlaneMark[mark.Planes.Length];
        for (int i = 0; i < planes.Length; i++)
        {
            var plane = mark.Planes[i];
            if (Returns(plane.Plane))
            {
                planes[i] = new TilePlaneData().Mark();
                continue;
            }
            var layers = (object?[])plane.Layers.Clone();
            var blocks = (TileNativeBlock?[])plane.Blocks.Clone();
            for (int j = 0; j < layers.Length; j++)
            {
                if (!Returns(layers[j])) continue;
                layers[j] = null;
                blocks[j] = null;
            }
            planes[i] = new(plane.Plane, layers, blocks);
        }
        return new()
        {
            Planes = planes,
            Objects = Exclude(mark.Objects, values => Returns(values.Tags?.List) ? values with { Tags = null } : values),
            Markers = Exclude(mark.Markers, values => Returns(values.Tags?.List) ? values with { Tags = null } : values),
        };
    }

    private TileListMark<TItem, TValue> Exclude<TItem, TValue>(TileListMark<TItem, TValue> mark, Func<TValue, TValue> change)
        where TItem : class where TValue : class
    {
        List<TItem> items = [];
        List<TValue> values = [];
        for (int i = 0; i < mark.Items.Length; i++)
        {
            if (Returns(mark.Items[i])) continue;
            items.Add(mark.Items[i]);
            values.Add(change(mark.Values[i]));
        }
        return new(items.ToArray(), values.ToArray());
    }

    private bool Returns(object? item) => item is not null && _replacements.ContainsKey(item);

    internal void ChooseReplacements()
    {
        foreach (var (original, replacement) in _replacements)
            replacement.Use = IsElsewhere(original);
    }

    internal T Get<T>(T original) where T : class =>
        _replacements.TryGetValue(original, out var replacement) && replacement.Use ? (T)replacement.Item : original;

    private static void UnlinkTags(TileList<string> list)
    {
        switch (list.Keeper)
        {
            case TileObject item: item.Tags = null; break;
            case TileMarker marker: marker.Tags = null; break;
        }
    }

    internal TileList<string>? PutBackTags(TileTagValues? values)
    {
        if (values is not { } tags) return null;
        var list = Get(tags.List);
        if (list.Keeper is not null) UnlinkTags(list);
        list.PutBack(tags.Items);
        return list;
    }

    private bool IsElsewhere(object thing)
    {
        if (RegionOf(thing) is { } region) return !owns(region);
        return thing switch
        {
            TileLayer<short> layer => IsFreeOwned(layer.Plane),
            TileLayer<ushort> layer => IsFreeOwned(layer.Plane),
            TileLayer<byte> layer => IsFreeOwned(layer.Plane),
            TileList<string> tags => IsFreeOwned(tags.Keeper),
            _ => false,
        };
    }

    private bool IsFreeOwned(object? owner) => owner is not null && !_replacements.ContainsKey(owner);

    internal static TileRegion? RegionOf(object thing) => thing switch
    {
        TileRegion region => region,
        TilePlaneData plane => plane.Region,
        TileLayer<short> layer => layer.Plane?.Region,
        TileLayer<ushort> layer => layer.Plane?.Region,
        TileLayer<byte> layer => layer.Plane?.Region,
        TileObject item => item.Place?.Region,
        TileMarker marker => marker.Place?.Region,
        TileList<string> { Keeper: TileObject item } => item.Place?.Region,
        TileList<string> { Keeper: TileMarker marker } => marker.Place?.Region,
        _ => null,
    };
}
