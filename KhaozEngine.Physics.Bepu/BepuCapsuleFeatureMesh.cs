using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Physics.Bepu;

internal static class BepuCapsuleFeatureMesh
{
    internal static CapsuleFeatureStatus Capture(Simulation simulation, TypedIndex index, in RigidPose pose,
        out CapsuleFeatureMesh? captured, bool usesSourceTriangles)
    {
        captured = null;
        if (!BepuInstalledPose.TryCreate(pose, out var map)) return CapsuleFeatureStatus.Unsupported;
        ref Mesh installed = ref simulation.Shapes.GetShape<Mesh>(index.Index);
        if (installed.Scale != Vector3.One) return CapsuleFeatureStatus.Unsupported;
        var triangles = installed.Triangles;
        RigidPose installedPose = pose;
        return CapsuleFeatureMeshCapture.Capture(triangles.Length, i =>
        {
            ref Triangle triangle = ref triangles[i];
            return (triangle.A, triangle.B, triangle.C);
        }, map, out captured, usesSourceTriangles: usesSourceTriangles,
            transform: (local, world) => CapsuleFeatureGeometry.TransformVertices(local, installedPose, map, world));
    }
}
