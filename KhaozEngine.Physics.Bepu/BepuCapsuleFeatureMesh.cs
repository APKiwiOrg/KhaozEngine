using System;
using System.Collections.Generic;
using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using KhaozEngine.Physics;

namespace KhaozEngine.Physics.Bepu;

internal static class BepuCapsuleFeatureMesh
{
    internal static CapsuleFeatureStatus Capture(Simulation simulation, TypedIndex index, in RigidPose pose,
        out CapsuleFeatureMesh? captured, bool usesSourceTriangles)
    {
        captured = null;
        if (!CapsuleFeatureGeometry.ProveInstalledPose(pose)) return CapsuleFeatureStatus.Unsupported;
        ref Mesh installed = ref simulation.Shapes.GetShape<Mesh>(index.Index);
        if (installed.Scale != Vector3.One) return CapsuleFeatureStatus.Unsupported;
        int count = installed.Triangles.Length;
        if (count > CapsuleFeatureMesh.MaximumTriangles) return CapsuleFeatureStatus.CapacityExceeded;
        if (count < 1) return CapsuleFeatureStatus.Unsupported;
        var local = new List<Vector3>();
        var ids = new Dictionary<Vector3, int>();
        var faces = new int[count][];
        for (int i = 0; i < count; i++)
        {
            ref Triangle triangle = ref installed.Triangles[i];
            Vector3[] source = [triangle.A, triangle.B, triangle.C];
            faces[i] = new int[3];
            for (int j = 0; j < 3; j++)
            {
                Vector3 p = source[j];
                if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z) ||
                    MathF.Abs(p.X) > 64 || MathF.Abs(p.Y) > 64 || MathF.Abs(p.Z) > 64)
                    return CapsuleFeatureStatus.Unsupported;
                p = new(p.X == 0 ? 0 : p.X, p.Y == 0 ? 0 : p.Y, p.Z == 0 ? 0 : p.Z);
                if (!ids.TryGetValue(p, out int vertex))
                {
                    vertex = local.Count;
                    ids.Add(p, vertex);
                    local.Add(p);
                }
                faces[i][j] = vertex;
            }
        }
        Vector3[] localArray = local.ToArray();
        CapsuleFeatureStatus transformed = CapsuleFeatureGeometry.TransformVertices(localArray, pose,
            out FeaturePoint[] world, out InstalledPoseOperator certifiedTransform);
        if (transformed != CapsuleFeatureStatus.Complete) return transformed;
        var mesh = new CapsuleFeatureMesh(localArray, world, faces, certifiedTransform, usesSourceTriangles: usesSourceTriangles);
        CapsuleFeatureStatus validated = mesh.Validate();
        if (validated == CapsuleFeatureStatus.Complete) captured = mesh;
        return validated;
    }
}
