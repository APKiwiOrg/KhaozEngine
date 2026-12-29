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

    internal void Reserve(TileRegionMark mark, object thing, bool wholeRegion)
    {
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
        for (int i = 0; i < mark.Objects.Items.Length; i++)
        {
            var item = mark.Objects.Items[i];
            bool wholeItem = wholeRegion || ReferenceEquals(thing, item);
            if (wholeItem && !_replacements.ContainsKey(item)) _replacements.Add(item, new(new TileObject()));
            ReserveTags(mark.Objects.Values[i].Tags, thing, wholeItem);
        }
        for (int i = 0; i < mark.Markers.Items.Length; i++)
        {
            var item = mark.Markers.Items[i];
            bool wholeItem = wholeRegion || ReferenceEquals(thing, item);
            if (wholeItem && !_replacements.ContainsKey(item)) _replacements.Add(item, new(new TileMarker()));
            ReserveTags(mark.Markers.Values[i].Tags, thing, wholeItem);
        }
    }

    private void ReserveTags(TileTagValues? values, object thing, bool wholeItem)
    {
        if (values is { } tags && (wholeItem || ReferenceEquals(thing, tags.List)) && !_replacements.ContainsKey(tags.List))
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
