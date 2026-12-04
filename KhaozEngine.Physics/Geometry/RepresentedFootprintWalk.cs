using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace KhaozEngine.Physics.Geometry;

internal readonly record struct FootprintFormAcquisition(ulong PlacementVersion, RepresentedSupportForm Form);

internal sealed class RepresentedFootprintWalk
{
    private readonly List<SupportPolygon> _polygons = [];
    private readonly List<SupportCurvedLeaf> _curves = [];
    private Source[] _sources = [];
    private StaticHandle? _observedStatic;
    private int _observedLeaf;

    internal FootprintFormAcquisition? Acquisition { get; private set; }

    internal void BeginObservation(StaticHandle target, int leafId)
    {
        _observedStatic = target;
        _observedLeaf = leafId;
        Acquisition = null;
    }

    internal void EndObservation()
    {
        _observedStatic = null;
        Acquisition = null;
    }

    internal RepresentedSupportForm? AcquireForm(in AdmittedColliderLeaf leaf)
    {
        var form = leaf.SupportForm;
        if (form is not null && _observedStatic is { } target && leaf.LogicalBodyId == target.Value &&
            leaf.LeafId == _observedLeaf && !leaf.Dynamic)
            Acquisition = new(leaf.PlacementVersion, form);
        return form;
    }

    private readonly record struct Source(bool Stored, int PolygonStart, int PolygonCount, int CurveStart, int CurveCount, int Work);

    internal bool ReusesGeometry { get; private set; }

    internal void Begin(ReadOnlySpan<AdmittedColliderLeaf> leaves, ReadOnlySpan<int> candidates)
    {
        _polygons.Clear();
        _curves.Clear();
        ReusesGeometry = CanRetain(leaves, candidates);
        if (!ReusesGeometry) return;
        if (_sources.Length < candidates.Length) Array.Resize(ref _sources, candidates.Length);
        Array.Clear(_sources, 0, candidates.Length);
    }

    private bool CanRetain(ReadOnlySpan<AdmittedColliderLeaf> leaves, ReadOnlySpan<int> candidates)
    {
        int remaining = SupportFootprintResult.MaximumElements;
        if (SupportReferenceEvaluation.Active || candidates.Length > remaining) return false;
        foreach (int candidate in candidates)
        {
            if (AcquireForm(leaves[candidate]) is not { } form) return false;
            remaining -= form.MaximumSources;
            if (remaining < 0) return false;
        }
        return true;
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
