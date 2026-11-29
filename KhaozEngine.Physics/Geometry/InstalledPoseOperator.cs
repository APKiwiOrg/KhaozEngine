using System;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

/// <summary>One common source-backed affine operator, not independent world-vertex boxes.
/// Legacy coefficients contain both readings. Support captures the pinned scalar/SIMD point map.
/// A strictly positive determinant carries exact local topology. It grants no output error budget.</summary>
internal readonly struct InstalledPoseOperator
{
    internal FeaturePoint X { get; }
    internal FeaturePoint Y { get; }
    internal FeaturePoint Z { get; }
    internal FeaturePoint Translation { get; }
    internal FeaturePoint RepresentedX { get; }
    internal FeaturePoint RepresentedY { get; }
    internal FeaturePoint RepresentedZ { get; }
    internal FeatureNumber Determinant { get; }
    internal GeometryVector GramDiagonalDeparture { get; }
    internal GeometryVector GramOffDiagonal { get; }
    internal FeaturePoint InverseTransposeX { get; }
    internal FeaturePoint InverseTransposeY { get; }
    internal FeaturePoint InverseTransposeZ { get; }
    internal bool IsResolved { get; }
    internal bool IsExactlyRigid { get; }

    internal InstalledPoseOperator(FeaturePoint x, FeaturePoint y, FeaturePoint z, Vector3 translation,
        FeaturePoint representedX, FeaturePoint representedY, FeaturePoint representedZ)
    {
        this = default;
        X = x; Y = y; Z = z;
        Translation = FeaturePoint.Exact(translation);
        RepresentedX = representedX; RepresentedY = representedY; RepresentedZ = representedZ;
        FeaturePoint yz = FeaturePoint.Cross(y, z), zx = FeaturePoint.Cross(z, x), xy = FeaturePoint.Cross(x, y);
        Determinant = FeaturePoint.Dot(x, yz);
        if (Determinant.Sign != GeometrySign.Positive) return;
        FeatureNumber xx = FeaturePoint.Dot(x, x), yy = FeaturePoint.Dot(y, y), zz = FeaturePoint.Dot(z, z);
        FeatureNumber xdy = FeaturePoint.Dot(x, y), xdz = FeaturePoint.Dot(x, z), ydz = FeaturePoint.Dot(y, z);
        FeatureNumber one = FeatureNumber.Exact(1);
        GramDiagonalDeparture = new(xx.Subtract(one).Bounds, yy.Subtract(one).Bounds, zz.Subtract(one).Bounds);
        GramOffDiagonal = new(xdy.Bounds, xdz.Bounds, ydz.Bounds);
        FeatureNumber reciprocal = one.Divide(Determinant);
        InverseTransposeX = FeaturePoint.Scale(yz, reciprocal);
        InverseTransposeY = FeaturePoint.Scale(zx, reciprocal);
        InverseTransposeZ = FeaturePoint.Scale(xy, reciprocal);
        IsResolved = GramDiagonalDeparture.IsResolved && GramOffDiagonal.IsResolved &&
            InverseTransposeX.IsResolved && InverseTransposeY.IsResolved && InverseTransposeZ.IsResolved;
        IsExactlyRigid = IsResolved && EqualsExact(xx, 1) && EqualsExact(yy, 1) && EqualsExact(zz, 1) &&
            EqualsExact(xdy, 0) && EqualsExact(xdz, 0) && EqualsExact(ydz, 0) && EqualsExact(Determinant, 1);
    }

    InstalledPoseOperator(in InstalledPoseOperator source, Vector3 position)
    {
        this = source;
        Translation = FeaturePoint.Exact(position);
    }

    // Translation changes none of the already proved rotation, determinant or Gram data.
    internal InstalledPoseOperator WithTranslation(Vector3 position) => IsResolved &&
        Within(position, RepresentedGeometryTransforms.MaximumPositionMagnitude) ? new(this, position) : default;

    /// <summary>Lets CertifiedHullSweepLifetimeTests corrupt only X while preserving every captured derived coefficient.</summary>
    internal InstalledPoseOperator WithXForTests(FeaturePoint x) => new(this, x);

    InstalledPoseOperator(in InstalledPoseOperator source, FeaturePoint x)
    {
        this = source;
        X = x;
    }

    /// <summary>Lets RepresentedSource tests supply mismatched source and represented bases to source admission.</summary>
    internal static InstalledPoseOperator CreateForTests(FeaturePoint x, FeaturePoint y, FeaturePoint z,
        Vector3 translation, FeaturePoint representedX, FeaturePoint representedY, FeaturePoint representedZ) =>
        new(x, y, z, translation, representedX, representedY, representedZ);

    // Real coefficients use the same polynomial as Matrix3x3.cs:279-304. FeatureNumber's bounded
    // equalities may certify a real coefficient exactly, but a finite Matrix3x3 alone never can.
    internal static void RealCoefficients(Quaternion q, out FeaturePoint basisX, out FeaturePoint basisY,
        out FeaturePoint basisZ)
    {
        FeatureNumber x = FeatureNumber.Exact(q.X), y = FeatureNumber.Exact(q.Y);
        FeatureNumber z = FeatureNumber.Exact(q.Z), w = FeatureNumber.Exact(q.W);
        FeatureNumber x2 = x.Add(x), y2 = y.Add(y), z2 = z.Add(z);
        FeatureNumber xx = x2.Multiply(x), yy = y2.Multiply(y), zz = z2.Multiply(z);
        FeatureNumber xy = x2.Multiply(y), xz = x2.Multiply(z), xw = x2.Multiply(w);
        FeatureNumber yz = y2.Multiply(z), yw = y2.Multiply(w), zw = z2.Multiply(w);
        FeatureNumber one = FeatureNumber.Exact(1);
        basisX = new(one.Subtract(yy).Subtract(zz), xy.Add(zw), xz.Subtract(yw));
        basisY = new(xy.Subtract(zw), one.Subtract(xx).Subtract(zz), yz.Add(xw));
        basisZ = new(xz.Add(yw), yz.Subtract(xw), one.Subtract(xx).Subtract(yy));
    }

    internal static bool TryCreateRepresented(in Pose pose, in RepresentedBasis basis, out InstalledPoseOperator result)
    {
        result = default;
        if (!Within(pose.Position, RepresentedGeometryTransforms.MaximumPositionMagnitude) ||
            !RepresentedGeometryTransforms.QuaternionNormWithinBand(pose.Orientation) ||
            !Within(basis.X, 2) || !Within(basis.Y, 2) || !Within(basis.Z, 2)) return false;
        FeaturePoint x = FeaturePoint.Exact(basis.X), y = FeaturePoint.Exact(basis.Y), z = FeaturePoint.Exact(basis.Z);
        result = new(x, y, z, pose.Position, x, y, z);
        return result.IsResolved;
    }

    internal FeaturePoint Direction(FeaturePoint local, bool exactZeroProducts = false) => !IsResolved ? default : FeaturePoint.Add(
        FeaturePoint.Add(FeaturePoint.Scale(X, local.X, exactZeroProducts), FeaturePoint.Scale(Y, local.Y, exactZeroProducts)),
        FeaturePoint.Scale(Z, local.Z, exactZeroProducts));

    internal FeaturePoint Point(Vector3 local, bool exactZeroProducts = false) =>
        FeaturePoint.Add(Direction(FeaturePoint.Exact(local), exactZeroProducts), Translation);

    internal FeaturePoint Edge(Vector3 a, Vector3 b, bool exactZeroProducts = false) =>
        Direction(FeaturePoint.Subtract(FeaturePoint.Exact(b), FeaturePoint.Exact(a)), exactZeroProducts);

    // Transpose is the pinned operational local map. It is deliberately not called an inverse.
    internal GeometryVector RoundedTranspose(GeometryVector world) => new(
        InstalledPoseOperations.Dot(world, RepresentedX.Bounds),
        InstalledPoseOperations.Dot(world, RepresentedY.Bounds),
        InstalledPoseOperations.Dot(world, RepresentedZ.Bounds));

    internal GeometryVector RoundedDirection(GeometryVector local) => new(
        InstalledPoseOperations.Dot(local, new(RepresentedX.X.Bounds, RepresentedY.X.Bounds, RepresentedZ.X.Bounds)),
        InstalledPoseOperations.Dot(local, new(RepresentedX.Y.Bounds, RepresentedY.Y.Bounds, RepresentedZ.Y.Bounds)),
        InstalledPoseOperations.Dot(local, new(RepresentedX.Z.Bounds, RepresentedY.Z.Bounds, RepresentedZ.Z.Bounds)));

    internal static bool Contains(GeometryInterval bounds, double value) => bounds.IsResolved &&
        double.IsFinite(value) && bounds.Lower <= value && bounds.Upper >= value;

    internal static bool Within(Vector3 value, float bound) => float.IsFinite(value.X) && float.IsFinite(value.Y) &&
        float.IsFinite(value.Z) && MathF.Abs(value.X) <= bound && MathF.Abs(value.Y) <= bound && MathF.Abs(value.Z) <= bound;

    static bool EqualsExact(FeatureNumber value, double expected) => value.IsExact && value.Value == expected;
}
