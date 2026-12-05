using System;
using System.Collections.Generic;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

internal static class CapsuleFeatureTopology
{
    internal const int MaximumLeaves = 64;
    internal const int MaximumFaces = 256;
    // Euler and degree >= 3 give V <= 2F-4, E <= 3F-6 and 2E <= 6F-12 for a strict convex solid.
    internal const int MaximumVertices = 508;
    internal const int MaximumFaceEntries = 1524;

    // Box corner i has +X when bit 0 is set, +Y for bit 1 and +Z for bit 2. Faces are -X, +X, -Y, +Y, -Z, +Z.
    internal static readonly int[][] BoxFaces = [[0, 4, 6, 2], [1, 3, 7, 5], [0, 1, 5, 4], [2, 6, 7, 3], [0, 2, 3, 1], [4, 5, 7, 6]];

    internal static Vector3[] BoxVertices(Vector3 half, CapsuleFeatureCaptureScratch? scratch = null)
    {
        Vector3[] local = scratch?.Locals(8) ?? new Vector3[8];
        WriteBoxVertices(half, local);
        return local;
    }

    internal static void WriteBoxVertices(Vector3 half, Span<Vector3> vertices)
    {
        for (int i = 0; i < vertices.Length; i++)
            vertices[i] = new((i & 1) == 0 ? -half.X : half.X,
                (i & 2) == 0 ? -half.Y : half.Y,
                (i & 4) == 0 ? -half.Z : half.Z);
    }

    internal static CapsuleFeatureStatus TransformVertices(Vector3[] local, in InstalledPoseOperator transform,
        FeaturePoint[] world)
    {
        for (int i = 0; i < local.Length; i++)
        {
            CapsuleFeatureStatus status = TransformVertex(local[i], transform, out world[i]);
            if (status != CapsuleFeatureStatus.Complete) return status;
        }
        return CapsuleFeatureStatus.Complete;
    }

    /// <summary>Transforms one local vertex through a proved installed pose within the supported coordinate bounds.</summary>
    internal static CapsuleFeatureStatus TransformVertex(Vector3 point, in Pose seamPose,
        in InstalledPoseOperator transform, out FeaturePoint world, bool exactZeroProducts = false)
    {
        world = default;
        if (!Within(point, RepresentedGeometryTransforms.MaximumLocalMagnitude)) return CapsuleFeatureStatus.Unsupported;
        GeometryVector enclosure = RepresentedGeometryTransforms.PosePoint(seamPose, point);
        if (!enclosure.IsResolved) return CapsuleFeatureStatus.Unsupported;
        return TransformVertex(point, transform, out world, exactZeroProducts);
    }

    internal static CapsuleFeatureStatus TransformVertex(Vector3 point, in InstalledPoseOperator transform,
        out FeaturePoint world, bool exactZeroProducts = false)
    {
        world = default;
        if (!Within(point, RepresentedGeometryTransforms.MaximumLocalMagnitude)) return CapsuleFeatureStatus.Unsupported;
        world = transform.Point(point, exactZeroProducts);
        if (!world.IsResolved) return CapsuleFeatureStatus.Unresolved;
        if (!world.Within(2048)) return CapsuleFeatureStatus.Unsupported;
        return CapsuleFeatureStatus.Complete;
    }

    internal static bool Within(Vector3 p, float maximum) => float.IsFinite(p.X) && float.IsFinite(p.Y) &&
        float.IsFinite(p.Z) && MathF.Abs(p.X) <= maximum && MathF.Abs(p.Y) <= maximum && MathF.Abs(p.Z) <= maximum;
}
