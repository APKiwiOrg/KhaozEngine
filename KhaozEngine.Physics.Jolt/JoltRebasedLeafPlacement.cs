using System;
using System.Numerics;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Physics.Jolt;

internal struct JoltRebasedLeafPlacement
{
    private Quaternion _orientation;
    private RepresentedBasis _basis;
    private GeometryVector _rotated;

    internal bool TryPlace(in InstalledColliderLeaf placement, in AdmittedColliderLeaf prior,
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

    private bool Encloses(in InstalledColliderLeaf placement, in PhysicsAabb local)
    {
        var center = placement.Pose.Position;
        var bounds = placement.Bounds;
        if (placement.Basis is not { } basis)
            return placement.Pose.Orientation == Quaternion.Identity &&
                EnclosesAlignedAxis(local.Lower.X, local.Upper.X, center.X, bounds.Lower.X, bounds.Upper.X) &&
                EnclosesAlignedAxis(local.Lower.Y, local.Upper.Y, center.Y, bounds.Lower.Y, bounds.Upper.Y) &&
                EnclosesAlignedAxis(local.Lower.Z, local.Upper.Z, center.Z, bounds.Lower.Z, bounds.Upper.Z);

        var orientation = placement.Pose.Orientation;
        if (!_rotated.IsResolved || _orientation != orientation || _basis != basis)
        {
            _rotated = Project(orientation, basis, local);
            _orientation = orientation;
            _basis = basis;
        }
        return EnclosesAxis(_rotated.X, center.X, bounds.Lower.X, bounds.Upper.X) &&
            EnclosesAxis(_rotated.Y, center.Y, bounds.Lower.Y, bounds.Upper.Y) &&
            EnclosesAxis(_rotated.Z, center.Z, bounds.Lower.Z, bounds.Upper.Z);
    }

    private static GeometryVector Project(Quaternion orientation, in RepresentedBasis basis, in PhysicsAabb local)
    {
        var x = GeometryInterval.Enclose(local.Lower.X, local.Upper.X);
        var y = GeometryInterval.Enclose(local.Lower.Y, local.Upper.Y);
        var z = GeometryInterval.Enclose(local.Lower.Z, local.Upper.Z);
        // Outward interval products enclose every point of the cached local box, including both
        // the quaternion coefficient graph and the represented native matrix.
        RepresentedGeometryTransforms.QuaternionCoefficients(orientation, out var a, out var b, out var c);
        if (!a.IsResolved || !b.IsResolved || !c.IsResolved) return default;
        return new(Rotate(a.X, b.X, c.X, basis.X.X, basis.Y.X, basis.Z.X),
            Rotate(a.Y, b.Y, c.Y, basis.X.Y, basis.Y.Y, basis.Z.Y),
            Rotate(a.Z, b.Z, c.Z, basis.X.Z, basis.Y.Z, basis.Z.Z));

        GeometryInterval Rotate(GeometryInterval a, GeometryInterval b, GeometryInterval c, float u, float v, float w) =>
            Include(a, u).Multiply(x).Add(Include(b, v).Multiply(y)).Add(Include(c, w).Multiply(z));
    }

    private static GeometryInterval Include(GeometryInterval coefficient, float represented) =>
        GeometryInterval.Enclose(Math.Min(coefficient.Lower, represented), Math.Max(coefficient.Upper, represented));

    private static bool EnclosesAlignedAxis(float localLower, float localUpper, float center, float lower, float upper) =>
        // Each native bound is exactly representable in binary64, so strict comparison leaves one outward ULP.
        lower < (double)localLower + center && upper > (double)localUpper + center;

    private static bool EnclosesAxis(GeometryInterval offset, float center, float lower, float upper)
    {
        var extent = offset.Add(GeometryInterval.Exact(center));
        return extent.IsResolved && lower <= extent.Lower && upper >= extent.Upper;
    }
}
