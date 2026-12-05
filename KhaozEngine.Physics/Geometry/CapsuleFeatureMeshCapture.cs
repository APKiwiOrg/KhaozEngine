using System;
using System.Collections.Generic;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

internal static class CapsuleFeatureMeshCapture
{
    internal static CapsuleFeatureStatus Capture(int count, Func<int, (Vector3 A, Vector3 B, Vector3 C)> triangle,
        in InstalledPoseOperator map, out CapsuleFeatureMesh? mesh, int leafId = 0,
        ReadOnlyMemory<int> authoredFaces = default, AuthoredMeshInventory? inventory = null,
        bool usesSourceTriangles = false, Func<Vector3[], FeaturePoint[], CapsuleFeatureStatus>? transform = null,
        bool topologyOnly = false)
    {
        mesh = null;
        if (count > CapsuleFeatureMesh.MaximumTriangles) return CapsuleFeatureStatus.CapacityExceeded;
        if (count < 1) return CapsuleFeatureStatus.Unsupported;
        var local = new List<Vector3>();
        var ids = new Dictionary<Vector3, int>();
        var faces = new int[count][];
        for (int i = 0; i < count; i++)
        {
            var (a, b, c) = triangle(i);
            ReadOnlySpan<Vector3> points = [a, b, c];
            var face = new int[3];
            for (int j = 0; j < face.Length; j++)
            {
                Vector3 point = points[j];
                if (!InstalledPoseOperator.Within(point, 64)) return CapsuleFeatureStatus.Unsupported;
                point = new(point.X == 0 ? 0 : point.X, point.Y == 0 ? 0 : point.Y, point.Z == 0 ? 0 : point.Z);
                if (!ids.TryGetValue(point, out int index))
                {
                    index = local.Count;
                    ids.Add(point, index);
                    local.Add(point);
                }
                face[j] = index;
            }
            faces[i] = face;
        }
        Vector3[] positions = local.ToArray();
        var world = new FeaturePoint[positions.Length];
        if (!topologyOnly)
        {
            var placement = transform is null ? CapsuleFeatureTopology.TransformVertices(positions, map, world)
                : transform(positions, world);
            if (placement != CapsuleFeatureStatus.Complete) return placement;
        }
        var captured = new CapsuleFeatureMesh(positions, world, faces, map, leafId, authoredFaces, inventory,
            usesSourceTriangles);
        var status = captured.Validate(topologyOnly);
        if (status == CapsuleFeatureStatus.Complete) mesh = captured;
        return status;
    }
}
