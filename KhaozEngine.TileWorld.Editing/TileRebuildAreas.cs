using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>Collects declared and derived rebuild areas in edit order.</summary>
sealed class TileRebuildAreas
{
    const int IndexAfter = 4;
    readonly record struct Extent(int Plane, int Width, int Height);

    readonly List<TileDirtyRect> _ordered = [];
    HashSet<TileDirtyRect>? _exact;
    Dictionary<Extent, List<TileRect>>? _byExtent;
    Dictionary<(string Layer, int Plane), int>? _layers;
    int _widest, _tallest;

    internal IReadOnlyList<TileDirtyRect> Ordered => _ordered;

    internal void AddNamed(TileDirtyRect area)
    {
        if (area.FoliageLayerId is { } layer) AddLayer(area, layer);
        else if (!Contains(area)) Add(area);
    }

    internal void AddDerived(TileDirtyRect area)
    {
        if (area.FoliageLayerId is { } layer) AddLayer(area, layer);
        else if (!Contains(area) && !IsCovered(area)) Add(area);
    }

    /// <summary>A layer is grown again as one area on each plane. Ground never stands in for it, nor it for ground.</summary>
    void AddLayer(TileDirtyRect area, string layer)
    {
        if ((_layers ??= []).TryGetValue((layer, area.Plane), out int at))
        {
            _ordered[at] = area with { Rect = _ordered[at].Rect.Union(area.Rect) };
            return;
        }
        _layers.Add((layer, area.Plane), _ordered.Count);
        _ordered.Add(area);
    }

    bool Contains(TileDirtyRect area)
    {
        if (_exact is null && _ordered.Count >= IndexAfter) _exact = [.. _ordered];
        return _exact?.Contains(area) ?? _ordered.Contains(area);
    }

    void Add(TileDirtyRect area)
    {
        _ordered.Add(area);
        _exact?.Add(area);
        _widest = Math.Max(_widest, area.Rect.Width);
        _tallest = Math.Max(_tallest, area.Rect.Height);
        if (_byExtent is not null) Index(area);
    }

    bool IsCovered(TileDirtyRect area)
    {
        TileRect rect = area.Rect;
        if (rect.Width > _widest || rect.Height > _tallest ||
            (rect.Width == _widest && rect.Height == _tallest))
            return false;

        if (_byExtent is null)
        {
            _byExtent = [];
            foreach (TileDirtyRect existing in _ordered) Index(existing);
        }

        foreach (var (extent, candidates) in _byExtent)
        {
            if (extent.Plane != area.Plane || extent.Width < rect.Width || extent.Height < rect.Height ||
                (extent.Width == rect.Width && extent.Height == rect.Height))
                continue;
            foreach (TileRect candidate in candidates)
                if (candidate.X <= rect.X && candidate.Z <= rect.Z && candidate.X1 >= rect.X1 && candidate.Z1 >= rect.Z1)
                    return true;
        }
        return false;
    }

    void Index(TileDirtyRect area)
    {
        if (area.FoliageLayerId is not null) return;
        var extent = new Extent(area.Plane, area.Rect.Width, area.Rect.Height);
        if (!_byExtent!.TryGetValue(extent, out var candidates))
        {
            candidates = [];
            _byExtent.Add(extent, candidates);
        }
        candidates.Add(area.Rect);
    }
}
