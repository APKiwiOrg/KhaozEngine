using System;
using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;

namespace KhaozEngine.Physics.Bepu;

internal static class CapsuleBoxFractionSweep
{
    internal const uint PolicyVersion = CapsuleBoxFractionSweepProof.PolicyVersion;
    internal const int MaximumCells = CapsuleBoxFractionSweepProof.MaximumCells;
    internal const int MaximumDepth = CapsuleBoxFractionSweepProof.MaximumDepth;

    internal static bool TrySweep(Shapes shapes, TypedIndex shape, RigidPose pose, Vector3 centre,
        float radius, float halfCylinderLength, Vector3 displacement, double maximumFractionWidth,
        int maximumCells, out double lower, out double? upper)
    {
        lower = default;
        upper = null;
        return CapsuleSweepGeometry.TryReadIdentityBox(shapes, shape, pose, out Box box) &&
            CapsuleBoxFractionSweepProof.TrySweep(pose.Position, new Vector3(box.HalfWidth, box.HalfHeight, box.HalfLength), centre, radius,
                halfCylinderLength, displacement, maximumFractionWidth, maximumCells, out lower, out upper);
    }
}
