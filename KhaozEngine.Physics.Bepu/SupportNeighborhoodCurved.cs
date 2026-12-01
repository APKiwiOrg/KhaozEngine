using System;
using System.Collections.Generic;
using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using KhaozEngine.Physics;

namespace KhaozEngine.Physics.Bepu;

/// <summary>Sphere, capsule and cylinder leaves of one installed static, under the same installed pose and compound
/// composition proofs as polyhedron leaves. Box and hull leaves have their own owner, and a polyhedron leaf never
/// refuses the curved leaves beside it. A cylinder's base alignment is its compound leaf pose, so the composed
/// world pose already carries the lift.</summary>
internal static class SupportNeighborhoodCurved
{
    internal static CapsuleFeatureStatus Capture(Simulation simulation, TypedIndex shape, in RigidPose pose,
        List<SupportCurvedLeaf> leaves)
    {
        leaves.Clear();
        bool compound = shape.Type == default(Compound).TypeId;
        if (!compound && !Curved(shape)) return CapsuleFeatureStatus.Complete;
        // Leaf proves this same pose first and refuses it as Unsupported.
        if (!compound) return Leaf(simulation, shape, pose, 0, leaves);
        // The compound root and composition gates are shared with box and hull leaves, so they use the support door.
        if (!BepuInstalledPose.TryCreateSupport(pose, out _)) return CapsuleFeatureStatus.Unsupported;
        ref Compound installed = ref simulation.Shapes.GetShape<Compound>(shape.Index);
        if (installed.Children.Length is 0 or > CapsuleFeatureTopology.MaximumLeaves)
            return CapsuleFeatureStatus.Unsupported;
        for (int i = 0; i < installed.Children.Length; i++)
        {
            ref var child = ref installed.Children[i];
            if (!Curved(child.ShapeIndex)) continue;
            if (!BepuInstalledPose.TryCreateSupport(child.LocalPose, out _)) return CapsuleFeatureStatus.Unsupported;
            // Exactly the pinned backend's composition, including its represented rounding.
            Compound.GetWorldPose(child.LocalPose, pose, out RigidPose worldPose);
            if (!BepuPoseComposition.ProveSupportComposition(child.LocalPose, pose, worldPose))
                return CapsuleFeatureStatus.Unsupported;
            CapsuleFeatureStatus status = Leaf(simulation, child.ShapeIndex, worldPose, i, leaves);
            if (status != CapsuleFeatureStatus.Complete) return status;
        }
        return CapsuleFeatureStatus.Complete;
    }

    // Both doors admit the leaf pose through the support factory. Curved sizes retain their independent 64 m domain.
    internal static CapsuleFeatureStatus Leaf(Simulation simulation, TypedIndex index, in RigidPose pose, int leafId,
        List<SupportCurvedLeaf> leaves)
    {
        if (!BepuInstalledPose.TryCreateSupport(pose, out InstalledPoseOperator transform))
            return CapsuleFeatureStatus.Unsupported;
        SupportCurvedShape shape;
        float radius, half;
        if (index.Type == default(Sphere).TypeId)
        {
            shape = SupportCurvedShape.Sphere;
            radius = simulation.Shapes.GetShape<Sphere>(index.Index).Radius;
            half = 0;
        }
        else if (index.Type == default(Capsule).TypeId)
        {
            ref Capsule capsule = ref simulation.Shapes.GetShape<Capsule>(index.Index);
            shape = SupportCurvedShape.Capsule;
            (radius, half) = (capsule.Radius, capsule.HalfLength);
        }
        else
        {
            ref Cylinder cylinder = ref simulation.Shapes.GetShape<Cylinder>(index.Index);
            shape = SupportCurvedShape.Cylinder;
            (radius, half) = (cylinder.Radius, cylinder.HalfLength);
        }
        const float local = 64f;
        if (!(radius > 0 && radius <= local) || !(half >= 0 && half <= local) ||
            (shape == SupportCurvedShape.Cylinder && half == 0))
            return CapsuleFeatureStatus.Unsupported;
        return SupportCurvedGeometry.Leaf(shape, radius, half, pose.Position, leafId, transform, leaves);
    }

    internal static CapsuleFeatureStatus Leaf(SupportCurvedShape shape, float radius, float half,
        in RigidPose pose, int leafId, List<SupportCurvedLeaf> leaves)
    {
        if (!BepuInstalledPose.TryCreateSupport(pose, out InstalledPoseOperator transform))
            return CapsuleFeatureStatus.Unsupported;
        return SupportCurvedGeometry.Leaf(shape, radius, half, pose.Position, leafId, transform, leaves);
    }

    static bool Curved(TypedIndex shape) => shape.Type == default(Sphere).TypeId ||
        shape.Type == default(Capsule).TypeId || shape.Type == default(Cylinder).TypeId;
}
