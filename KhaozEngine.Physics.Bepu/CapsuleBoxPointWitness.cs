using System;
using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;

namespace KhaozEngine.Physics.Bepu;

internal static class CapsuleBoxPointWitness
{
    internal static GeometrySign Classify(Shapes shapes, TypedIndex shape, RigidPose pose,
        ReadOnlySpan<double> centre, float radius, float halfCylinderLength) =>
        CapsuleSweepGeometry.TryReadIdentityBox(shapes, shape, pose, out Box box)
            ? CapsuleBoxPointWitnessProof.Classify(pose.Position, new Vector3(box.HalfWidth, box.HalfHeight, box.HalfLength), centre, radius, halfCylinderLength)
            : GeometrySign.Unresolved;

    internal static GeometrySign ClassifyEnclosure(Shapes shapes, TypedIndex shape, RigidPose pose,
        GeometryVector centre, float radius, float halfCylinderLength) =>
        CapsuleSweepGeometry.TryReadIdentityBox(shapes, shape, pose, out Box box)
            ? CapsuleBoxPointWitnessProof.ClassifyEnclosure(pose.Position, new Vector3(box.HalfWidth, box.HalfHeight, box.HalfLength), centre, radius, halfCylinderLength)
            : GeometrySign.Unresolved;
}
