using System;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

/// <summary>Operation correspondence only. Each primitive encloses its real expression and
/// binary32 evaluation. These non-affine rounded point boxes never establish finite topology.</summary>
internal static class InstalledPoseOperations
{
    internal static GeometryInterval Add(GeometryInterval a, GeometryInterval b) => a.Add(b).EncloseSingleRounding();
    internal static GeometryInterval Subtract(GeometryInterval a, GeometryInterval b) => a.Subtract(b).EncloseSingleRounding();
    internal static GeometryInterval Multiply(GeometryInterval a, GeometryInterval b) => a.Multiply(b).EncloseSingleRounding();
    internal static GeometryInterval Abs(GeometryInterval value) => !value.IsResolved ? default : GeometryInterval.Enclose(
        value.Lower <= 0 && value.Upper >= 0 ? 0 : Math.Min(Math.Abs(value.Lower), Math.Abs(value.Upper)),
        Math.Max(Math.Abs(value.Lower), Math.Abs(value.Upper)));
    internal static GeometryVector Add(GeometryVector a, GeometryVector b) => new(Add(a.X, b.X), Add(a.Y, b.Y), Add(a.Z, b.Z));
    internal static GeometryVector Subtract(GeometryVector a, GeometryVector b) =>
        new(Subtract(a.X, b.X), Subtract(a.Y, b.Y), Subtract(a.Z, b.Z));
    internal static GeometryVector Scale(GeometryVector a, GeometryInterval b) =>
        new(Multiply(a.X, b), Multiply(a.Y, b), Multiply(a.Z, b));
    internal static GeometryVector Negate(GeometryVector a) => new(Negate(a.X), Negate(a.Y), Negate(a.Z));
    static GeometryInterval Negate(GeometryInterval a) => !a.IsResolved ? default : GeometryInterval.Enclose(-a.Upper, -a.Lower);

    internal static GeometryInterval Dot(GeometryVector a, GeometryVector b)
    {
        GeometryInterval x = Multiply(a.X, b.X), y = Multiply(a.Y, b.Y), z = Multiply(a.Z, b.Z);
        // Wide source uses (x+y)+z. Scalar Vector3.Dot may reduce in another order. Retaining
        // all three pairings also retains skipped intermediate roundings, without assuming FMA.
        return Hull(Hull(Add(Add(x, y), z), Add(Add(x, z), y)), Add(Add(y, z), x));
    }

    internal static GeometryVector Cross(GeometryVector a, GeometryVector b) => new(
        Subtract(Multiply(a.Y, b.Z), Multiply(a.Z, b.Y)),
        Subtract(Multiply(a.Z, b.X), Multiply(a.X, b.Z)),
        Subtract(Multiply(a.X, b.Y), Multiply(a.Y, b.X)));

    internal static GeometryVector Normalize(GeometryVector value)
    {
        // CapsuleTriangleTester.cs:139-147 uses rounded raw edges, cross, Length, reciprocal,
        // Scale and Dot. Normalization has positive scale only after this zero-free proof.
        GeometryInterval squared = Add(Add(value.X.Square().EncloseSingleRounding(),
            value.Y.Square().EncloseSingleRounding()), value.Z.Square().EncloseSingleRounding());
        if (!squared.IsResolved || squared.Lower <= 0) return default;
        GeometryInterval length = squared.Sqrt().EncloseSingleRounding();
        if (!length.IsResolved || length.Lower <= 0) return default;
        GeometryInterval reciprocal = GeometryInterval.Exact(1).Divide(length).EncloseSingleRounding();
        return Scale(value, reciprocal);
    }

    static GeometryInterval Hull(GeometryInterval a, GeometryInterval b) => !a.IsResolved || !b.IsResolved ? default
        : GeometryInterval.Enclose(Math.Min(a.Lower, b.Lower), Math.Max(a.Upper, b.Upper));

    internal static bool Contains(GeometryVector bounds, Vector3 value) => InstalledPoseOperator.Contains(bounds.X, value.X) &&
        InstalledPoseOperator.Contains(bounds.Y, value.Y) && InstalledPoseOperator.Contains(bounds.Z, value.Z);
}
