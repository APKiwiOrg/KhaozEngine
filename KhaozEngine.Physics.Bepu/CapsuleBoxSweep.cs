using System;
using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;

namespace KhaozEngine.Physics.Bepu;

internal static class CapsuleBoxSweep
{
    internal static CapsuleSweepResult Sweep(Shapes shapes, TypedIndex shape, RigidPose pose,
        Vector3 centre, float radius, float halfCylinderLength, Vector3 displacement,
        float maximumErrorMetres, int maximumCells) =>
        CapsuleSweepGeometry.TryReadIdentityBox(shapes, shape, pose, out Box box)
            ? CapsuleBoxSweepProof.Sweep(pose.Position, new Vector3(box.HalfWidth, box.HalfHeight, box.HalfLength), centre, radius, halfCylinderLength,
                displacement, maximumErrorMetres, maximumCells)
            : default;
}
