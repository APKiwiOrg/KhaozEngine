using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics;


namespace KhaozEngine.Physics.Geometry;

/// <summary>One published element and, for a polygon, the geometry its joins are decided on.</summary>
internal readonly record struct SupportMember(SupportPolygon? Polygon, SupportElement Element);

/// <summary>Collects the support neighborhood of one upright probe. Membership is decided by the lower bound of
/// each element's separation interval, so an element is included whenever it may lie within the band. Elements
/// are ordered by static handle then element id. Capacity is checked atomically after every member and join is
/// known, and nothing reaches the caller's spans before the result is constructed. One instance is loaned to one
/// query at a time and reused for query after query, so a warm query allocates nothing.</summary>
internal class SupportNeighborhoodProof
{
    // Broadphase bounds are binary32 boxes from the backend. This margin keeps every static whose geometry may
    // reach the band in the candidate set, and the exact membership test then decides.
    const float BroadphaseMargin = 0.01f;

    readonly SupportSegmentPolygon _kernel = new();
    readonly SupportTangentKernel _tangents = new();
    internal readonly SupportPolygonPool PolygonPool = new();
    readonly List<SupportMember> _members = [];
    internal readonly List<SupportCurvedLeaf> Curves = [];
    internal readonly List<SupportPolygon> Polygons = [];
    internal readonly double[] Low = new double[3], High = new double[3];
    ulong[] _matrix = [];
    internal FeaturePoint Start { get; private set; }
    internal FeaturePoint End { get; private set; }
    FeaturePoint _direction;
    FeatureNumber _radius;
    double _band;

    /// <summary>Starts a query for <paramref name="probe"/> at <paramref name="pose"/>, dropping everything the last
    /// query left behind.</summary>
    internal void Begin(CapsuleShape probe, Pose pose, float bandMetres)
    {
        _members.Clear();
        PolygonPool.Reset();
        FeaturePoint center = FeaturePoint.Exact(pose.Position);
        FeatureNumber half = FeatureNumber.Exact(probe.Length).Multiply(FeatureNumber.Exact(0.5));
        Start = new FeaturePoint(center.X, center.Y.Subtract(half), center.Z);
        FeaturePoint end = new(center.X, center.Y.Add(half), center.Z);
        End = end;
        _direction = FeaturePoint.Subtract(end, Start);
        _radius = FeatureNumber.Exact(probe.Radius);
        _band = bandMetres;
        for (int axis = 0; axis < 3; axis++)
        {
            Low[axis] = Math.Min(SupportGeometry.Component(Start, axis).Lower, SupportGeometry.Component(end, axis).Lower);
            High[axis] = Math.Max(SupportGeometry.Component(Start, axis).Upper, SupportGeometry.Component(end, axis).Upper);
        }
        IsResolved = Start.Within(2048) && end.Within(2048) && _direction.IsResolved;
        _tangents.Reset(Start, end, _radius.Bounds, _band);
    }

    internal bool IsResolved { get; private set; }

    internal GeometryInterval Reach => _radius.Bounds.Add(GeometryInterval.Exact(_band));

    internal static PhysicsAabb CandidateBounds(CapsuleShape probe, Pose pose, float bandMetres)
    {
        GeometryInterval reach = GeometryInterval.Exact(probe.Radius).Add(GeometryInterval.Exact(bandMetres))
            .Add(GeometryInterval.Exact(BroadphaseMargin));
        GeometryInterval height = GeometryInterval.Exact(probe.Length * 0.5).Add(reach);
        return new(new(Down(pose.Position.X, reach), Down(pose.Position.Y, height), Down(pose.Position.Z, reach)),
            new(Up(pose.Position.X, reach), Up(pose.Position.Y, height), Up(pose.Position.Z, reach)));
    }

    static float Down(float centre, GeometryInterval extent) =>
        FloatUlp.Down((float)GeometryInterval.Exact(centre).Subtract(GeometryInterval.Exact(extent.Upper)).Lower);

    static float Up(float centre, GeometryInterval extent) =>
        FloatUlp.Up((float)GeometryInterval.Exact(centre).Add(GeometryInterval.Exact(extent.Upper)).Upper);

    internal CapsuleFeatureStatus CollectSource(StaticHandle seam)
    {
        foreach (SupportPolygon polygon in Polygons)
            if (Consider(polygon) == GeometrySign.Unresolved) return CapsuleFeatureStatus.Unsupported;
        foreach (SupportCurvedLeaf leaf in Curves)
        {
            for (int part = 0; part < leaf.Parts; part++)
            {
                GeometrySign member = _tangents.Measure(seam, leaf, part, out SupportElement element);
                if (member == GeometrySign.Unresolved) return CapsuleFeatureStatus.Unsupported;
                // Tangent elements are never joined, so they carry no polygon.
                if (member == GeometrySign.Positive)
                {
                    SupportQueryDiagnostics.Record(SupportQueryCounter.Members);
                    _members.Add(new(null, element));
                }
            }
        }
        return CapsuleFeatureStatus.Complete;
    }

    /// <summary>Adds the polygon when it is a member. Unresolved means the bounded arithmetic failed.</summary>
    internal GeometrySign Consider(SupportPolygon polygon)
    {
        SupportQueryDiagnostics.Record(SupportQueryCounter.Polygons);
        double reach = _radius.Bounds.Add(GeometryInterval.Exact(_band)).Upper;
        if (SupportGeometry.BoxGap(Low, High, polygon.Low, polygon.High) > reach) return GeometrySign.Negative;
        SupportQueryDiagnostics.Record(SupportQueryCounter.Extrema);
        SupportDistance distance = _kernel.Measure(Start, _direction, polygon, _band);
        if (!distance.IsResolved) return GeometrySign.Unresolved;
        GeometryInterval separation = GeometryInterval.Enclose(distance.Lower, distance.Upper)
            .Subtract(_radius.Bounds);
        if (!separation.IsResolved) return GeometrySign.Unresolved;
        if (separation.Lower > _band || !distance.Front) return GeometrySign.Negative;
        GeometryVectorOutput normal = GeometryVectorOperations.Publish(
            GeometryVectorOperations.Normalize(polygon.Normal.Bounds));
        GeometryVectorOutput witness = GeometryVectorOperations.Publish(distance.Witness);
        if (!normal.IsResolved || !witness.IsResolved) return GeometrySign.Unresolved;
        SupportQueryDiagnostics.Record(SupportQueryCounter.Members);
        _members.Add(new(polygon, new SupportElement(polygon.Static, SupportElementKind.Polygon, polygon.ElementId,
            normal.Value, normal.Error, witness.Value, witness.Error, separation.Lower, separation.Upper)));
        return GeometrySign.Positive;
    }

    /// <summary>Orders the members, decides every join into the symmetric bit matrix and commits both spans
    /// together, or refuses atomically when the element span or the matrix for the member count does not fit.</summary>
    internal SupportNeighborhoodResult Publish(IPhysicsWorld receiver, IPhysicsQueryLease lease,
        Span<SupportElement> elements, Span<ulong> joins)
    {
        _members.Sort(static (a, b) => a.Element.Static.Value != b.Element.Static.Value
            ? a.Element.Static.Value.CompareTo(b.Element.Static.Value)
            : a.Element.ElementId.CompareTo(b.Element.ElementId));
        int count = _members.Count;
        int stride = SupportNeighborhoodResult.JoinWordsFor(count);
        if (count > SupportNeighborhoodResult.MaximumElements || elements.Length < count ||
            joins.Length < count * stride)
        {
            SupportQueryDiagnostics.Refusal(CapsuleFeatureStatus.CapacityExceeded);
            return SupportNeighborhoodResult.Refused(CapsuleFeatureStatus.CapacityExceeded, count);
        }
        if (_matrix.Length < count * stride) _matrix = new ulong[count * stride];
        Span<ulong> matrix = _matrix.AsSpan(0, count * stride);
        matrix.Clear();
        for (int first = 0; first < count; first++)
        {
            SupportPolygon? a = _members[first].Polygon;
            if (a is null) continue;
            for (int second = first + 1; second < count; second++)
            {
                SupportPolygon? b = _members[second].Polygon;
                SupportQueryDiagnostics.Record(SupportQueryCounter.JoinPairs);
                if (b is null || SupportNeighborhoodJoins.Separated(a, b, _band))
                {
                    SupportQueryDiagnostics.Record(SupportQueryCounter.JoinsPruned);
                    continue;
                }
                GeometrySign joined = SupportNeighborhoodJoins.Joined(a, b, _band, _kernel);
                if (joined == GeometrySign.Unresolved)
                    return SupportNeighborhoodResult.Refused(CapsuleFeatureStatus.Unsupported);
                if (joined != GeometrySign.Positive) continue;
                SupportQueryDiagnostics.Record(SupportQueryCounter.JoinsProved);
                matrix[first * stride + second / 64] |= 1UL << (second % 64);
                matrix[second * stride + first / 64] |= 1UL << (first % 64);
            }
        }
        // Construct first: lifecycle or structural failure must not expose a written prefix.
        SupportNeighborhoodResult result = SupportNeighborhoodResult.Completed(receiver, lease, count);
        for (int i = 0; i < count; i++) elements[i] = _members[i].Element;
        matrix.CopyTo(joins);
        return result;
    }

}
