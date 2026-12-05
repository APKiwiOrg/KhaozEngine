using System;
using System.Numerics;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Physics.Jolt;

internal static class JoltRebasedLeafPlacement
{
    internal static bool TryPlace(in InstalledColliderLeaf placement, in AdmittedColliderLeaf prior,
        in PhysicsAabb local, out AdmittedColliderLeaf leaf)
    {
        leaf = default;
        if (prior.Represented is not { } represented ||
            prior.Pose.Orientation != placement.Pose.Orientation || prior.Basis != placement.Basis ||
            placement.ExactMap is not null || placement.ErrorMetres != 0 ||
            !local.IsValid || !placement.Bounds.IsValid || !PhysicsAabb.Finite(placement.Pose.Position))
            return false;

        if (!Encloses(placement, local)) return false;
        leaf = new(placement, represented, prior.OwnedFeatureIds);
        return true;
    }

    private static bool Encloses(in InstalledColliderLeaf placement, in PhysicsAabb local)
    {
        var x = GeometryInterval.Enclose(local.Lower.X, local.Upper.X);
        var y = GeometryInterval.Enclose(local.Lower.Y, local.Upper.Y);
        var z = GeometryInterval.Enclose(local.Lower.Z, local.Upper.Z);
        var center = placement.Pose.Position;
        var bounds = placement.Bounds;
        if (placement.Basis is not { } basis)
            return placement.Pose.Orientation == Quaternion.Identity &&
                EnclosesAxis(x, center.X, bounds.Lower.X, bounds.Upper.X) &&
                EnclosesAxis(y, center.Y, bounds.Lower.Y, bounds.Upper.Y) &&
                EnclosesAxis(z, center.Z, bounds.Lower.Z, bounds.Upper.Z);

        // Outward interval products enclose every point of the cached local box, including both
        // the quaternion coefficient graph and the represented native matrix.
        RepresentedGeometryTransforms.QuaternionCoefficients(placement.Pose.Orientation, out var a, out var b, out var c);
        if (!a.IsResolved || !b.IsResolved || !c.IsResolved) return false;
        return EnclosesAxis(Rotate(a.X, b.X, c.X, basis.X.X, basis.Y.X, basis.Z.X), center.X, bounds.Lower.X, bounds.Upper.X) &&
            EnclosesAxis(Rotate(a.Y, b.Y, c.Y, basis.X.Y, basis.Y.Y, basis.Z.Y), center.Y, bounds.Lower.Y, bounds.Upper.Y) &&
            EnclosesAxis(Rotate(a.Z, b.Z, c.Z, basis.X.Z, basis.Y.Z, basis.Z.Z), center.Z, bounds.Lower.Z, bounds.Upper.Z);

        GeometryInterval Rotate(GeometryInterval a, GeometryInterval b, GeometryInterval c, float u, float v, float w) =>
            Include(a, u).Multiply(x).Add(Include(b, v).Multiply(y)).Add(Include(c, w).Multiply(z));
    }

    private static GeometryInterval Include(GeometryInterval coefficient, float represented) =>
        GeometryInterval.Enclose(Math.Min(coefficient.Lower, represented), Math.Max(coefficient.Upper, represented));

    private static bool EnclosesAxis(GeometryInterval offset, float center, float lower, float upper)
    {
        var extent = offset.Add(GeometryInterval.Exact(center));
        return extent.IsResolved && lower <= extent.Lower && upper >= extent.Upper;
    }
}
