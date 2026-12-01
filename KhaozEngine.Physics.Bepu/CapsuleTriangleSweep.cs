using System;
using System.Numerics;
using BepuPhysics.Collidables;

namespace KhaozEngine.Physics.Bepu;

internal static class CapsuleTriangleSweep
{
    internal static CapsuleSweepResult Sweep(InstalledSweepGeometry geometry, in InstalledSweepLeaf triangle,
        Vector3 centre, float radius, float halfCylinderLength, Vector3 displacement, QueryFilter filter,
        float maximumErrorMetres, ref CapsuleSweepWork work, CapsuleSweepScratch scratch)
    {
        InstalledSweepLeaf? continuation = null;
        var pose = new BepuPhysics.RigidPose(triangle.Pose.Position, triangle.Pose.Orientation);
        if (geometry.SweepCompanion is { } native && native.TryPose(pose, out var map))
            continuation = native.ProofLeaf(native.LeafPose, map);
        return CapsuleTriangleProof.Sweep(triangle, continuation, TriangleWide.DegenerateTriangleEpsilon, centre,
            radius, halfCylinderLength, displacement, filter, maximumErrorMetres, ref work, scratch);
    }
}
