using System;
using System.Numerics;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Physics.Jolt;

internal static class JoltSweepCorrespondence
{
    internal static bool IsPermutation(in RepresentedBasis basis) =>
        UnitPermutation(basis.X) && UnitPermutation(basis.Y) && UnitPermutation(basis.Z) &&
        Vector3.Dot(basis.X, basis.Y) == 0 && Vector3.Dot(basis.X, basis.Z) == 0 &&
        Vector3.Dot(basis.Y, basis.Z) == 0;

    private static bool UnitPermutation(Vector3 axis)
    {
        Vector3 magnitude = Vector3.Abs(axis);
        return magnitude == Vector3.UnitX || magnitude == Vector3.UnitY || magnitude == Vector3.UnitZ;
    }

    // Pinned convex casts subtract the query start from target COM before mapping the cast into target space.
    internal static bool Sample(in InstalledSweepLeaf leaf, Vector3 centre, Vector3 delta, float fraction,
        out CapsuleSweepSourceSample sample)
    {
        var basis = JoltEvidencePublisher.Basis(leaf.Pose.Orientation);
        Vector3 offset = -(leaf.Pose.Position - centre);
        Vector3 local = Transpose(basis, offset) + fraction * Transpose(basis, delta);
        sample = new(local, Transpose(basis, Vector3.UnitY));
        return PhysicsAabb.Finite(local);
    }

    internal static bool Error(in InstalledSweepLeaf leaf, Vector3 centre, Vector3 delta, float half, out double error)
    {
        Vector3 p = leaf.Pose.Position;
        double x = Component(centre.X, p.X, delta.X);
        double y = Component(centre.Y, p.Y, delta.Y);
        double z = Component(centre.Z, p.Z, delta.Z);
        error = Math.BitIncrement(x + y + z);
        return double.IsFinite(error) && error <= CapsuleGeneralSweepPolicy.MaximumErrorMetres;

        static double Component(float start, float origin, float movement)
        {
            double offset = (double)start - origin;
            double displacement = Math.Abs((double)movement);
            const double unitRoundoff = 1.0 / (1 << 24);
            double subtraction = Math.Abs((double)(start - origin) - offset);
            double product = displacement * unitRoundoff;
            double addition = (Math.Abs(offset) + subtraction + displacement + product) * unitRoundoff;
            return Math.BitIncrement(subtraction + product + addition);
        }
    }

    private static Vector3 Transpose(RepresentedBasis basis, Vector3 value) =>
        new(Vector3.Dot(basis.X, value), Vector3.Dot(basis.Y, value), Vector3.Dot(basis.Z, value));
}
