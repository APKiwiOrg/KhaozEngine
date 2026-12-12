using System;
using System.Numerics;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Physics.Fixtures;

internal sealed class AuthoredTerrainEvidence(ContactTerrainScene scene) : IPhysicsStaticEvidence
{
    public PhysicsEvidenceStatus CaptureStaticEvidence(IPhysicsQueryLease lease, Vector3 minimum, Vector3 maximum,
        int maximumFeatures, PhysicsEvidenceVisitor visitor)
    {
        lease.AssertCurrent();
        Assert.Same(scene.World, lease.SourceWorld);
        int count = 0;
        Span<PhysicsEvidencePoint> points = stackalloc PhysicsEvidencePoint[3];
        for (int i = 0; i < scene.Installed.Handles.Count; i++)
        {
            var collider = scene.Colliders.Colliders[scene.Installed.ColliderIndices[i]];
            var mesh = Assert.IsType<TriangleMeshShape>(collider.Shape);
            Assert.Equal(Quaternion.Identity, collider.Pose.Orientation);
            Vector3 translation = collider.Pose.Position - lease.Origin;
            for (int triangle = 0; triangle < mesh.Indices.Length / 3; triangle++)
            {
                Vector3 a = mesh.Vertices[mesh.Indices[3 * triangle]] + translation;
                Vector3 b = mesh.Vertices[mesh.Indices[3 * triangle + 1]] + translation;
                Vector3 c = mesh.Vertices[mesh.Indices[3 * triangle + 2]] + translation;
                if (Outside(Vector3.Min(a, Vector3.Min(b, c)), maximum) ||
                    Outside(minimum, Vector3.Max(a, Vector3.Max(b, c)))) continue;
                if (++count > maximumFeatures) return PhysicsEvidenceStatus.CapacityExceeded;
                points[0] = new(a.X, a.Y, a.Z);
                points[1] = new(b.X, b.Y, b.Z);
                points[2] = new(c.X, c.Y, c.Z);
                if (!visitor(new(scene.Installed.Handles[i], 0, triangle, PhysicsEvidenceKind.Triangle, default, 0, 0),
                    points)) return PhysicsEvidenceStatus.CapacityExceeded;
            }
        }

        return PhysicsEvidenceStatus.Complete;

        static bool Outside(Vector3 lower, Vector3 upper) =>
            lower.X > upper.X || lower.Y > upper.Y || lower.Z > upper.Z;
    }
}
