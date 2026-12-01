using System;
using System.Collections.Generic;
using System.Numerics;

using static KhaozEngine.Physics.Geometry.SupportCurvedArithmetic;

namespace KhaozEngine.Physics.Geometry;

internal enum SupportCurvedShape : byte { Sphere, Capsule, Cylinder }

/// <summary>A curved leaf measured from its installed world centre and normalized local Y axis.</summary>
internal readonly record struct SupportCurvedLeaf(int LeafId, SupportCurvedShape Shape, GeometryVector Centre,
    GeometryVector Axis, double Radius, double HalfLength, GeometryVector AcrossX, GeometryVector AcrossY,
    GeometryVector AcrossZ, Vector3 SourceColumn, ReadOnlyMemory<int> AuthoredParts = default)
{
    internal int ElementId(int part) => LeafId * SupportPolygons.FaceStride +
        (AuthoredParts.IsEmpty ? part : AuthoredParts.Span[part]);

    internal int Parts => Shape == SupportCurvedShape.Cylinder ? 3 : 1;

    internal GeometryVector Across(GeometryVector offset) => new(GeometryVectorOperations.Dot(AcrossX, offset),
        GeometryVectorOperations.Dot(AcrossY, offset), GeometryVectorOperations.Dot(AcrossZ, offset));
}

internal static class SupportCurvedGeometry
{
    internal const int Side = 0, TopCap = 1, BottomCap = 2;

    // The support operator's Y column is the represented point. The axis is the outward enclosure of its exact
    // normalization, and Across derives from that axis, so neither reads a second transform.
    internal static CapsuleFeatureStatus Leaf(SupportCurvedShape shape, float radius, float half, Vector3 position,
        int leafId, in InstalledPoseOperator transform, List<SupportCurvedLeaf> leaves,
        ReadOnlyMemory<int> authoredParts = default)
    {
        if (!RepresentedColumn(transform.Y, transform.RepresentedY, out Vector3 column))
            return CapsuleFeatureStatus.Unresolved;
        GeometryVector axis = GeometryVectorOperations.Normalize(FeaturePoint.Exact(column).Bounds);
        if (!axis.IsResolved) return CapsuleFeatureStatus.Unsupported;
        // I - axis * axis^T uses each offset component once, avoiding extra interval width in the radial projection.
        GeometryInterval one = GeometryInterval.Exact(1);
        GeometryInterval xy = Negate(axis.X.Multiply(axis.Y)), xz = Negate(axis.X.Multiply(axis.Z));
        GeometryInterval yz = Negate(axis.Y.Multiply(axis.Z));
        var acrossX = new GeometryVector(one.Subtract(axis.X.Square()), xy, xz);
        var acrossY = new GeometryVector(xy, one.Subtract(axis.Y.Square()), yz);
        var acrossZ = new GeometryVector(xz, yz, one.Subtract(axis.Z.Square()));
        if (!acrossX.IsResolved || !acrossY.IsResolved || !acrossZ.IsResolved) return CapsuleFeatureStatus.Unsupported;
        // Proofs enclose the installed world solid. Pair-relative Bepu evaluation can differ by about 1e-7 m.
        leaves.Add(new(leafId, shape, FeaturePoint.Exact(position).Bounds, axis, radius, half, acrossX, acrossY,
            acrossZ, column, authoredParts));
        return CapsuleFeatureStatus.Complete;
    }

    internal static bool RepresentedColumn(FeaturePoint point, FeaturePoint represented, out Vector3 column)
    {
        column = default;
        if (!Represented(point.X, represented.X, out float x) || !Represented(point.Y, represented.Y, out float y) ||
            !Represented(point.Z, represented.Z, out float z)) return false;
        column = new(x, y, z);
        return true;
    }

    // No interval midpoint or inexact value is cast. Signed zeros keep their bits.
    static bool Represented(FeatureNumber value, FeatureNumber represented, out float component)
    {
        component = (float)value.Value;
        return value.IsExact && represented.IsExact && component == value.Value &&
            BitConverter.DoubleToInt64Bits(value.Value) == BitConverter.DoubleToInt64Bits(represented.Value);
    }

    static GeometryInterval Negate(GeometryInterval value) =>
        !value.IsResolved ? default : GeometryInterval.Enclose(-value.Upper, -value.Lower);
}

/// <summary>Bounds the closest tangent support over an upright probe axis.</summary>
internal sealed class SupportTangentKernel
{
    const int MaximumSpans = 16;
    const int MaximumDepth = 64;
    // Spans this short along the axis are not split further.
    const double Resolution = 1.0 / (1 << 22);

    readonly record struct Sample(GeometryInterval Distance, GeometryInterval Height, GeometryVector Witness,
        GeometryVector Normal);

    readonly record struct Span(double Low, double High, Sample Sample);

    GeometryInterval _x, _z, _radius;
    double _low, _high, _certainLow, _certainHigh, _band;
    List<Span> _spans = [], _next = [];

    /// <summary>Sets the upright axis and separation band for the reused kernel.</summary>
    internal void Reset(FeaturePoint start, FeaturePoint end, GeometryInterval radius, double band)
    {
        _x = start.X.Bounds;
        _z = start.Z.Bounds;
        // The outer endpoints enclose the axis. Every height between the inner endpoints is certainly on it.
        _low = start.Y.Bounds.Lower;
        _high = end.Y.Bounds.Upper;
        _certainLow = start.Y.Bounds.Upper;
        _certainHigh = end.Y.Bounds.Lower;
        _radius = radius;
        _band = band;
    }

    /// <summary>Classifies tangent membership and publishes the element on a positive result.</summary>
    internal GeometrySign Measure(StaticHandle owner, in SupportCurvedLeaf leaf, int part, out SupportElement element) =>
        Measure(owner, leaf, part, false, out element);

    /// <summary>Returns the tangent membership verdict without publishing an element.</summary>
    internal GeometrySign MeasureSign(StaticHandle owner, in SupportCurvedLeaf leaf, int part) =>
        Measure(owner, leaf, part, !SupportReferenceEvaluation.Active && Bounded(leaf), out _);

    GeometrySign Measure(StaticHandle owner, in SupportCurvedLeaf leaf, int part, bool certify,
        out SupportElement element)
    {
        SupportQueryDiagnostics.Record(SupportQueryCounter.Extrema);
        element = default;
        double upper = double.PositiveInfinity;
        if (_certainLow <= _certainHigh &&
            (!Reach(leaf, part, _certainLow, ref upper) || !Reach(leaf, part, _certainHigh, ref upper)))
            return GeometrySign.Unresolved;
        Sample root = Evaluate(leaf, part, GeometryInterval.Enclose(_low, _high));
        if (!root.Distance.IsResolved) return GeometrySign.Unresolved;
        // Every axis point lies in the root span, so its upper bound is reached.
        upper = Math.Min(upper, root.Distance.Upper);
        _spans.Clear();
        _spans.Add(new(_low, _high, root));
        for (int depth = 0; ; depth++)
        {
            Prune(upper);
            if (_spans.Count == 0) return GeometrySign.Unresolved;
            if (GeometryInterval.Exact(Lowest()).Subtract(_radius).Lower > _band) return GeometrySign.Negative;
            if (certify && Certified(upper, out GeometrySign verdict)) return verdict;
            if (depth == MaximumDepth || _spans.Count * 2 > MaximumSpans || Narrow()) break;
            _next.Clear();
            foreach (Span span in _spans)
            {
                double middle = span.Low * 0.5 + span.High * 0.5;
                if (!(middle > span.Low && middle < span.High))
                {
                    _next.Add(span);
                    continue;
                }
                Sample first = Evaluate(leaf, part, GeometryInterval.Enclose(span.Low, middle));
                Sample second = Evaluate(leaf, part, GeometryInterval.Enclose(middle, span.High));
                if (!first.Distance.IsResolved || !second.Distance.IsResolved) return GeometrySign.Unresolved;
                _next.Add(new(span.Low, middle, first));
                _next.Add(new(middle, span.High, second));
                if (middle >= _certainLow && middle <= _certainHigh && !Reach(leaf, part, middle, ref upper))
                    return GeometrySign.Unresolved;
            }
            (_spans, _next) = (_next, _spans);
        }
        GeometryInterval separation = GeometryInterval.Enclose(Lowest(), upper).Subtract(_radius);
        if (!separation.IsResolved) return GeometrySign.Unresolved;
        if (separation.Lower > _band) return GeometrySign.Negative;
        bool front = false;
        GeometryVector normal = default, witness = default;
        for (int i = 0; i < _spans.Count; i++)
        {
            Sample sample = _spans[i].Sample;
            if (!sample.Normal.IsResolved || !sample.Witness.IsResolved) return GeometrySign.Negative;
            // An unresolved height never excludes a member.
            front |= !sample.Height.IsResolved || sample.Height.Upper >= -_band;
            // Hulls retain the extra uncertainty from near tangency or flat stretches of axis.
            normal = i == 0 ? sample.Normal : Hull(normal, sample.Normal);
            witness = i == 0 ? sample.Witness : Hull(witness, sample.Witness);
        }
        if (!front) return GeometrySign.Negative;
        GeometryVectorOutput publishedNormal = GeometryVectorOperations.Publish(normal);
        GeometryVectorOutput publishedWitness = GeometryVectorOperations.Publish(witness);
        if (!publishedNormal.IsResolved || !publishedWitness.IsResolved) return GeometrySign.Unresolved;
        element = new SupportElement(owner, SupportElementKind.Tangent,
            leaf.ElementId(part), publishedNormal.Value, publishedNormal.Error,
            publishedWitness.Value, publishedWitness.Error, separation.Lower, separation.Upper);
        return GeometrySign.Positive;
    }

    // Within Domain, subdivision preserves resolved bounds inside each kept span's intervals.
    // The front, normal and witness checks therefore remain true for every descendant.
    bool Certified(double upper, out GeometrySign verdict)
    {
        bool negative = true;
        GeometryInterval reached = GeometryInterval.Exact(upper).Subtract(_radius);
        // A reached bound that passes the upper-band check keeps every later minimum within that check.
        bool positive = reached.IsResolved && reached.Lower <= _band;
        foreach (Span span in _spans)
        {
            Sample sample = span.Sample;
            negative &= sample.Height.IsResolved && sample.Height.Upper < -_band;
            positive &= sample.Height.IsResolved && sample.Height.Lower >= -_band && Within(sample.Normal) &&
                Within(sample.Witness);
        }
        verdict = negative ? GeometrySign.Negative : positive ? GeometrySign.Positive : GeometrySign.Unresolved;
        return negative || positive;
    }

    // A bound far below overflow for every intermediate of Evaluate. With every input inside it, including the axis and
    // across rows, offsets stay below 2^21, dot products below 2^43, squares and their sums below 2^89, and a quotient by
    // a positive length lower bound, at least about 2^-538, scaled by a radius stays below 2^601. Unit axes keep the
    // squares far lower. The Positive certificate bounds the published normal and witness on their own.
    const double Domain = 1 << 20;

    bool Bounded(in SupportCurvedLeaf leaf) => Within(_x) && Within(_z) &&
        Within(GeometryInterval.Enclose(_low, _high)) && Within(_radius) && Within(leaf.Centre) &&
        Within(leaf.Axis) && Within(leaf.AcrossX) && Within(leaf.AcrossY) && Within(leaf.AcrossZ) &&
        Within(GeometryInterval.Exact(leaf.Radius)) && Within(GeometryInterval.Exact(leaf.HalfLength));

    static bool Within(GeometryVector value) => Within(value.X) && Within(value.Y) && Within(value.Z);

    static bool Within(GeometryInterval value) => value.IsResolved && value.Lower >= -Domain && value.Upper <= Domain;

    // A height certainly on the axis: its distance bound is reached.
    bool Reach(in SupportCurvedLeaf leaf, int part, double height, ref double upper)
    {
        Sample sample = Evaluate(leaf, part, GeometryInterval.Exact(height));
        if (!sample.Distance.IsResolved) return false;
        upper = Math.Min(upper, sample.Distance.Upper);
        return true;
    }

    void Prune(double upper)
    {
        // A span outside the reached bound cannot minimize distance. At least one span contains a reaching point.
        int kept = 0;
        for (int i = 0; i < _spans.Count; i++)
            if (_spans[i].Sample.Distance.Lower <= upper) _spans[kept++] = _spans[i];
        _spans.RemoveRange(kept, _spans.Count - kept);
    }

    double Lowest()
    {
        double lowest = double.PositiveInfinity;
        foreach (Span span in _spans) lowest = Math.Min(lowest, span.Sample.Distance.Lower);
        return lowest;
    }

    bool Narrow()
    {
        foreach (Span span in _spans)
            if (span.High - span.Low > Resolution) return false;
        return true;
    }

    /// <summary>Encloses closest points, normals and distances over the given probe height interval.</summary>
    Sample Evaluate(in SupportCurvedLeaf leaf, int part, GeometryInterval height)
    {
        SupportQueryDiagnostics.Record(SupportQueryCounter.TangentSamples);
        var point = new GeometryVector(_x, height, _z);
        GeometryVector offset = Subtract(point, leaf.Centre);
        if (leaf.Shape == SupportCurvedShape.Sphere) return Round(leaf.Centre, offset, leaf.Radius);
        GeometryInterval along = GeometryVectorOperations.Dot(offset, leaf.Axis);
        GeometryVector across = leaf.Across(offset);
        if (leaf.Shape == SupportCurvedShape.Capsule)
        {
            // Beside the core the offset from it is the offset across the axis. Beyond an end it is the offset from
            // that end. A span reaching both encloses both.
            GeometryInterval core = Clamp(along, leaf.HalfLength);
            // Each end is chosen by which side of the core it bounds, never by its sign, so a zero length capsule
            // whose ends are both zero still encloses every axis point.
            GeometryVector radial = default;
            if (along.Upper > -leaf.HalfLength && along.Lower < leaf.HalfLength) radial = across;
            if (along.Lower <= -leaf.HalfLength) radial = Join(radial, Beyond(offset, leaf.Axis, -leaf.HalfLength));
            if (along.Upper >= leaf.HalfLength) radial = Join(radial, Beyond(offset, leaf.Axis, leaf.HalfLength));
            return Round(Add(leaf.Centre, Scale(leaf.Axis, core)), radial, leaf.Radius);
        }
        GeometryInterval distance = SupportGeometry.Length(across);
        GeometryInterval radius = GeometryInterval.Exact(leaf.Radius), half = GeometryInterval.Exact(leaf.HalfLength);
        if (part == SupportCurvedGeometry.Side)
        {
            // Radial from the axis, at the axis point's height clamped to the side.
            GeometryVector outward = Divide(across, distance);
            GeometryInterval above = distance.Subtract(radius);
            GeometryInterval beyond = Positive(InstalledPoseOperations.Abs(along).Subtract(half));
            GeometryVector level = Add(leaf.Centre, Scale(leaf.Axis, Clamp(along, leaf.HalfLength)));
            return new(Hypot(above, beyond), above, Add(level, Scale(outward, radius)), outward);
        }
        // A cap is the disc at one end, normal along the axis. Inside the rim the closest point is straight down
        // the axis, and outside it is on the rim.
        GeometryInterval sign = GeometryInterval.Exact(part == SupportCurvedGeometry.TopCap ? 1 : -1);
        GeometryVector normal = Scale(leaf.Axis, sign);
        GeometryInterval rise = along.Multiply(sign).Subtract(half);
        GeometryInterval outside = Positive(distance.Subtract(radius));
        GeometryVector centre = Add(leaf.Centre, Scale(normal, half));
        return new(Hypot(rise, outside), rise, Add(centre, Scale(across, Shrink(distance, leaf.Radius))), normal);
    }

    // The offset of an axis point from the core end at the signed half length.
    static GeometryVector Beyond(GeometryVector offset, GeometryVector axis, double end) =>
        Subtract(offset, Scale(axis, GeometryInterval.Exact(end)));

    static GeometryVector Join(GeometryVector enclosure, GeometryVector more) =>
        enclosure.IsResolved ? Hull(enclosure, more) : more;

    // Round about a core point: the closest surface point is radial from the core.
    static Sample Round(GeometryVector core, GeometryVector offset, double radius)
    {
        GeometryInterval length = SupportGeometry.Length(offset);
        GeometryInterval above = length.Subtract(GeometryInterval.Exact(radius));
        GeometryVector normal = Divide(offset, length);
        return new(InstalledPoseOperations.Abs(above), above, Add(core, Scale(normal, GeometryInterval.Exact(radius))),
            normal);
    }

    // min(1, radius / distance), the factor that brings a point outside the rim onto it.
    static GeometryInterval Shrink(GeometryInterval distance, double radius)
    {
        if (!distance.IsResolved) return default;
        GeometryInterval r = GeometryInterval.Exact(radius);
        double lower = distance.Upper <= radius ? 1 : r.Divide(GeometryInterval.Exact(distance.Upper)).Lower;
        double upper = distance.Lower <= radius ? 1 : r.Divide(GeometryInterval.Exact(distance.Lower)).Upper;
        return GeometryInterval.Enclose(Math.Min(1, lower), Math.Min(1, upper));
    }

    static GeometryInterval Clamp(GeometryInterval value, double half) => !value.IsResolved ? default
        : GeometryInterval.Enclose(Math.Clamp(value.Lower, -half, half), Math.Clamp(value.Upper, -half, half));

    static GeometryInterval Positive(GeometryInterval value) => !value.IsResolved ? default
        : GeometryInterval.Enclose(Math.Max(0, value.Lower), Math.Max(0, value.Upper));

    static GeometryInterval Hypot(GeometryInterval a, GeometryInterval b) =>
        SupportGeometry.Length(new GeometryVector(a, b, GeometryInterval.Exact(0)));
}
