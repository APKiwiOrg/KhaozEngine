using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace KhaozEngine.Physics.Geometry;

internal sealed class RepresentedFootprintWalk
{
    private readonly List<SupportPolygon> _polygons = [];
    private readonly List<SupportCurvedLeaf> _curves = [];
    private Source[] _sources = [];

    private readonly record struct Source(bool Stored, int PolygonStart, int PolygonCount, int CurveStart, int CurveCount, int Work);

    internal void Begin(int count)
    {
        if (_sources.Length < count) Array.Resize(ref _sources, count);
        Array.Clear(_sources, 0, count);
        _polygons.Clear();
        _curves.Clear();
    }

    internal bool TryRead(int index, List<SupportPolygon> polygons, List<SupportCurvedLeaf> curves, ref int work)
    {
        var source = _sources[index];
        if (!source.Stored) return false;
        work += source.Work;
        foreach (var polygon in CollectionsMarshal.AsSpan(_polygons).Slice(source.PolygonStart, source.PolygonCount))
            polygons.Add(polygon);
        foreach (ref readonly var curve in CollectionsMarshal.AsSpan(_curves).Slice(source.CurveStart, source.CurveCount))
            curves.Add(curve);
        return true;
    }

    internal void Store(int index, List<SupportPolygon> polygons, List<SupportCurvedLeaf> curves, int work)
    {
        _sources[index] = new(true, _polygons.Count, polygons.Count, _curves.Count, curves.Count, work);
        foreach (var polygon in CollectionsMarshal.AsSpan(polygons))
            _polygons.Add(polygon);
        foreach (ref readonly var curve in CollectionsMarshal.AsSpan(curves))
            _curves.Add(curve);
    }
}
