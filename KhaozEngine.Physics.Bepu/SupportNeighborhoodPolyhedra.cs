using System;
using System.Collections.Generic;
using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using KhaozEngine.Physics;

namespace KhaozEngine.Physics.Bepu;

/// <summary>Box and convex hull leaves of one installed static, captured through the shared topology cores
/// with a represented support operator and each face published as a polygon. Mesh and curved leaves have their own
/// owners. They are skipped here, and a curved leaf never refuses the polyhedral leaves beside it.</summary>
internal static class SupportNeighborhoodPolyhedra
{
    /// <summary>Captures every box and hull leaf of one static into <paramref name="leaves"/>, reusing
    /// <paramref name="scratch"/>. The leaves stay valid until the scratch is reset.</summary>
    internal static CapsuleFeatureStatus Capture(Simulation simulation, TypedIndex shape, in RigidPose pose,
        CapsuleFeatureCaptureScratch scratch, List<CapsuleFeaturePolyhedron> leaves)
    {
        leaves.Clear();
        bool compound = shape.Type == default(Compound).TypeId;
        if (!compound && !Polyhedral(shape)) return CapsuleFeatureStatus.Complete;
        CapsuleFeaturePolyhedron? leaf;
        CapsuleFeatureStatus status;
        if (compound)
        {
            if (!BepuInstalledPose.TryCreateSupport(pose, out _)) return CapsuleFeatureStatus.Unsupported;
            ref Compound installed = ref simulation.Shapes.GetShape<Compound>(shape.Index);
            if (installed.Children.Length is 0 or > CapsuleFeatureTopology.MaximumLeaves)
                return CapsuleFeatureStatus.Unsupported;
            for (int i = 0; i < installed.Children.Length; i++)
            {
                ref var child = ref installed.Children[i];
                if (!Polyhedral(child.ShapeIndex)) continue;
                if (!BepuInstalledPose.TryCreateSupport(child.LocalPose, out _)) return CapsuleFeatureStatus.Unsupported;
                // Exactly the pinned backend's composition, including its represented rounding.
                Compound.GetWorldPose(child.LocalPose, pose, out RigidPose worldPose);
                if (!BepuPoseComposition.ProveSupportComposition(child.LocalPose, pose, worldPose))
                    return CapsuleFeatureStatus.Unsupported;
                if (!BepuInstalledPose.TryCreateSupport(worldPose, out var transform)) return CapsuleFeatureStatus.Unsupported;
                status = CapsuleFeatureGeometry.CaptureLeaf(simulation, child.ShapeIndex, worldPose, child.LocalPose,
                    i, transform, scratch, out leaf);
                if (status != CapsuleFeatureStatus.Complete) return Admission(status);
                leaves.Add(leaf!);
            }
            return CapsuleFeatureStatus.Complete;
        }
        if (!BepuInstalledPose.TryCreateSupport(pose, out var singleTransform)) return CapsuleFeatureStatus.Unsupported;
        status = CapsuleFeatureGeometry.CaptureLeaf(simulation, shape, pose,
            new RigidPose(Vector3.Zero, Quaternion.Identity), 0, singleTransform, scratch, out leaf);
        if (status != CapsuleFeatureStatus.Complete) return Admission(status);
        leaves.Add(leaf!);
        return CapsuleFeatureStatus.Complete;
    }

    /// <summary>Complete-volume capture shares the released leaf installation and polygon ids. Curved leaves
    /// retain their released independent raw leaf identity for the footprint owner.</summary>
    internal static CapsuleFeatureStatus Capture(Simulation simulation, TypedIndex shape, in RigidPose pose,
        in SupportFootprintBounds bounds, CapsuleFeatureCaptureScratch scratch,
        List<CapsuleFeaturePolyhedron> leaves, List<SupportCurvedLeaf> curved)
    {
        leaves.Clear();
        curved.Clear();
        if (shape.Type != default(Compound).TypeId)
            return CaptureFootprintLeaf(simulation, shape, pose, new RigidPose(Vector3.Zero, Quaternion.Identity),
                0, bounds, scratch, leaves, curved);
        if (!BepuInstalledPose.TryCreateSupport(pose, out _)) return CapsuleFeatureStatus.Unsupported;
        ref Compound installed = ref simulation.Shapes.GetShape<Compound>(shape.Index);
        if (installed.Children.Length == 0) return CapsuleFeatureStatus.Unsupported;
        for (int i = 0; i < installed.Children.Length; i++)
        {
            ref var child = ref installed.Children[i];
            if (!BepuInstalledPose.TryCreateSupport(child.LocalPose, out _)) return CapsuleFeatureStatus.Unsupported;
            Compound.GetWorldPose(child.LocalPose, pose, out RigidPose worldPose);
            if (!BepuPoseComposition.ProveSupportComposition(child.LocalPose, pose, worldPose))
                return CapsuleFeatureStatus.Unsupported;
            CapsuleFeatureStatus status = CaptureFootprintLeaf(simulation, child.ShapeIndex, worldPose,
                child.LocalPose, i, bounds, scratch, leaves, curved);
            if (status != CapsuleFeatureStatus.Complete) return status;
        }
        return CapsuleFeatureStatus.Complete;
    }

    static CapsuleFeatureStatus CaptureFootprintLeaf(Simulation simulation, TypedIndex shape, in RigidPose pose,
        in RigidPose local, int id, in SupportFootprintBounds bounds, CapsuleFeatureCaptureScratch scratch,
        List<CapsuleFeaturePolyhedron> leaves, List<SupportCurvedLeaf> curved)
    {
        if (Polyhedral(shape))
        {
            if (!BepuInstalledPose.TryCreateSupport(pose, out var transform)) return CapsuleFeatureStatus.Unsupported;
            CapsuleFeatureStatus status = CapsuleFeatureGeometry.CaptureLeaf(simulation, shape, pose, local, id,
                transform, scratch, out CapsuleFeaturePolyhedron? leaf);
            if (status != CapsuleFeatureStatus.Complete) return Admission(status);
            leaves.Add(leaf!);
            return CapsuleFeatureStatus.Complete;
        }
        if (shape.Type != default(Sphere).TypeId && shape.Type != default(Capsule).TypeId &&
            shape.Type != default(Cylinder).TypeId) return CapsuleFeatureStatus.Unsupported;
        return SupportNeighborhoodCurved.Leaf(simulation, shape, pose, id, curved);
    }

    static bool Polyhedral(TypedIndex shape) =>
        shape.Type == default(Box).TypeId || shape.Type == default(ConvexHull).TypeId;

    // A non-manifold or nonconvex capture is ambiguous. Every other admission failure lies outside the proven
    // pose, size or numerical domain.
    static CapsuleFeatureStatus Admission(CapsuleFeatureStatus status) =>
        status == CapsuleFeatureStatus.Ambiguous ? CapsuleFeatureStatus.Ambiguous : CapsuleFeatureStatus.Unsupported;
}
