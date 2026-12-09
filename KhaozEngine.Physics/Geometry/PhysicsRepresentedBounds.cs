using System;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

internal static class PhysicsRepresentedBounds
{
    internal static bool Encloses(in AdmittedColliderLeaf leaf)
    {
        if (!PhysicsAabb.Finite(leaf.Pose.Position) ||
            !RepresentedGeometryTransforms.QuaternionNormWithinBand(leaf.Pose.Orientation)) return false;

        RepresentedGeometryTransforms.QuaternionCoefficients(leaf.Pose.Orientation, out var x, out var y, out var z);
        if (leaf.ExactMap is { } map)
        {
            if (!map.IsResolved || !map.Translation.SameExact(FeaturePoint.Exact(leaf.Pose.Position))) return false;
            x = Hull(Hull(x, map.X.Bounds), map.RepresentedX.Bounds);
            y = Hull(Hull(y, map.Y.Bounds), map.RepresentedY.Bounds);
            z = Hull(Hull(z, map.Z.Bounds), map.RepresentedZ.Bounds);
        }
        if (leaf.Basis is { } basis)
        {
            x = Hull(x, FeaturePoint.Exact(basis.X).Bounds);
            y = Hull(y, FeaturePoint.Exact(basis.Y).Bounds);
            z = Hull(z, FeaturePoint.Exact(basis.Z).Bounds);
        }
        GeometryVector center = FeaturePoint.Exact(leaf.Pose.Position).Bounds;
        switch (leaf.Represented)
        {
            case SphereShape sphere when Positive(sphere.Radius):
                return Contains(leaf, center, GeometryInterval.Exact(sphere.Radius));
            case CapsuleShape capsule when Positive(capsule.Radius) && Nonnegative(capsule.Length):
                return EncloseRound(leaf, center, x, y, z, capsule.Radius, capsule.Length, cylinder: false);
            case CylinderShape cylinder when Positive(cylinder.Radius) && Positive(cylinder.Length):
                return EncloseRound(leaf, center, x, y, z, cylinder.Radius, cylinder.Length, cylinder: true);
            case BoxShape box when Positive(box.HalfExtents.X) && Positive(box.HalfExtents.Y) && Positive(box.HalfExtents.Z):
                for (int i = 0; i < 8; i++)
                {
                    Vector3 h = box.HalfExtents;
                    Vector3 point = new((i & 1) == 0 ? -h.X : h.X, (i & 2) == 0 ? -h.Y : h.Y, (i & 4) == 0 ? -h.Z : h.Z);
                    if (!Contains(leaf, World(center, x, y, z, point), GeometryInterval.Exact(0))) return false;
                }
                return true;
            case SnapshotHullShape { Points: { Length: >= 4 } points }:
                return EncloseVertices(leaf, center, x, y, z, points);
            case SnapshotMeshShape { Vertices: { Length: >= 3 } vertices, Indices: { Length: >= 3 } indices }:
                if (indices.Length % 3 != 0) return false;
                foreach (int index in indices)
                    if ((uint)index >= (uint)vertices.Length ||
                        !Contains(leaf, World(center, x, y, z, vertices[index]), GeometryInterval.Exact(0))) return false;
                return true;
            default:
                return false;
        }
    }

    static bool EncloseVertices(in AdmittedColliderLeaf leaf, GeometryVector center, GeometryVector x,
        GeometryVector y, GeometryVector z, ReadOnlySpan<Vector3> vertices)
    {
        foreach (var vertex in vertices)
            if (!Contains(leaf, World(center, x, y, z, vertex), GeometryInterval.Exact(0))) return false;
        return true;
    }

    static bool EncloseRound(in AdmittedColliderLeaf leaf, GeometryVector center, GeometryVector x,
        GeometryVector y, GeometryVector z, float radius, float length, bool cylinder)
    {
        GeometryInterval r = GeometryInterval.Exact(radius), h = GeometryInterval.Exact((double)length * 0.5);
        return AxisContains(Extent(x.X, y.X, z.X), center.X, leaf.Bounds.Lower.X, leaf.Bounds.Upper.X, leaf.ErrorMetres) &&
            AxisContains(Extent(x.Y, y.Y, z.Y), center.Y, leaf.Bounds.Lower.Y, leaf.Bounds.Upper.Y, leaf.ErrorMetres) &&
            AxisContains(Extent(x.Z, y.Z, z.Z), center.Z, leaf.Bounds.Lower.Z, leaf.Bounds.Upper.Z, leaf.ErrorMetres);

        GeometryInterval Extent(GeometryInterval a, GeometryInterval b, GeometryInterval c)
        {
            GeometryInterval axial = Abs(b).Multiply(h);
            if (!cylinder) return axial.Add(r);
            GeometryInterval squared = a.Square().Add(c.Square());
            if (!squared.IsResolved) return default;
            // Outward addition can make the lower bound of the squared norm slightly negative.
            GeometryInterval radial = GeometryInterval.Enclose(Math.Max(0, squared.Lower), squared.Upper).Sqrt();
            return axial.Add(radial.Multiply(r));
        }
    }

    static GeometryVector Hull(GeometryVector a, GeometryVector b) => new(HullAxis(a.X, b.X),
        HullAxis(a.Y, b.Y), HullAxis(a.Z, b.Z));

    static GeometryInterval HullAxis(GeometryInterval a, GeometryInterval b) =>
        a.IsResolved && b.IsResolved ? GeometryInterval.Enclose(Math.Min(a.Lower, b.Lower), Math.Max(a.Upper, b.Upper)) : default;

    static GeometryInterval Abs(GeometryInterval v) => !v.IsResolved ? default : GeometryInterval.Enclose(
        v.Lower <= 0 && v.Upper >= 0 ? 0 : Math.Min(Math.Abs(v.Lower), Math.Abs(v.Upper)),
        Math.Max(Math.Abs(v.Lower), Math.Abs(v.Upper)));

    internal static bool MayIntersect(in PhysicsAabb local, in InstalledPoseOperator map, in PhysicsAabb aperture)
    {
        var world = MapBounds(local, map);
        return !world.IsResolved || (world.X.Lower <= aperture.Upper.X && world.X.Upper >= aperture.Lower.X &&
            world.Y.Lower <= aperture.Upper.Y && world.Y.Upper >= aperture.Lower.Y &&
            world.Z.Lower <= aperture.Upper.Z && world.Z.Upper >= aperture.Lower.Z);
    }

    internal static GeometryVector MapBounds(in PhysicsAabb local, in InstalledPoseOperator map) =>
        World(map.Translation.Bounds, map.X.Bounds, map.Y.Bounds, map.Z.Bounds,
            GeometryInterval.Enclose(local.Lower.X, local.Upper.X),
            GeometryInterval.Enclose(local.Lower.Y, local.Upper.Y),
            GeometryInterval.Enclose(local.Lower.Z, local.Upper.Z));

    static GeometryVector World(GeometryVector center, GeometryVector x, GeometryVector y, GeometryVector z, Vector3 point) =>
        World(center, x, y, z, GeometryInterval.Exact(point.X), GeometryInterval.Exact(point.Y),
            GeometryInterval.Exact(point.Z));

    static GeometryVector World(GeometryVector center, GeometryVector x, GeometryVector y, GeometryVector z,
        GeometryInterval px, GeometryInterval py, GeometryInterval pz) =>
        new(x.X.Multiply(px).Add(y.X.Multiply(py)).Add(z.X.Multiply(pz)).Add(center.X),
            x.Y.Multiply(px).Add(y.Y.Multiply(py)).Add(z.Y.Multiply(pz)).Add(center.Y),
            x.Z.Multiply(px).Add(y.Z.Multiply(py)).Add(z.Z.Multiply(pz)).Add(center.Z));

    static bool Contains(in AdmittedColliderLeaf leaf, GeometryVector point, GeometryInterval extent) =>
        AxisContains(extent, point.X, leaf.Bounds.Lower.X, leaf.Bounds.Upper.X, leaf.ErrorMetres) &&
        AxisContains(extent, point.Y, leaf.Bounds.Lower.Y, leaf.Bounds.Upper.Y, leaf.ErrorMetres) &&
        AxisContains(extent, point.Z, leaf.Bounds.Lower.Z, leaf.Bounds.Upper.Z, leaf.ErrorMetres);

    static bool AxisContains(GeometryInterval extent, GeometryInterval center, float lower, float upper, float error)
    {
        GeometryInterval padded = extent.Add(GeometryInterval.Exact(error));
        GeometryInterval min = center.Subtract(padded), max = center.Add(padded);
        return min.IsResolved && max.IsResolved && lower <= min.Lower && upper >= max.Upper;
    }

    static bool Positive(float value) => float.IsFinite(value) && value > 0;
    static bool Nonnegative(float value) => float.IsFinite(value) && value >= 0;
}
