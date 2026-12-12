using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class JoltRayEntryNormalTests
{
    [Theory, Trait("Category", "Native")]
    [Trait("Issue", "2142")]
    [InlineData("seam", 1)]
    [InlineData("interior", 0)]
    [InlineData("outside", 0)]
    public void RawAndEvidenceRaysUseTheIncidentFaceAtAPackedMeshSeam(string sample, int triangle)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var mesh = new TriangleMeshShape([new(0, 63, 0), new(7, 0, 0), new(7, 0, 2), new(16, 0, 0)],
            [0, 1, 2, 1, 3, 2]);
        StaticHandle target = world.AddStatic(mesh, Pose.Identity);
        using var lease = world.AcquireQueryReadLease();
        double edge = double.PositiveInfinity;
        float drift = 0;
        Assert.Equal(PhysicsEvidenceStatus.Complete, world.CaptureStaticEvidence(lease, new(-1), new(17, 64, 3), 2,
            (in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> points) =>
            {
                if (face.Static != target || face.Feature != 1) return true;
                foreach (var point in points) edge = Math.Min(edge, point.X);
                drift = face.AuthoredDriftMetres;
                return true;
            }));
        Assert.True(edge > 7 && edge - 7 <= drift);

        float x = sample switch
        {
            "seam" => 7,
            "outside" => MathF.BitDecrement((float)(edge - 2 * drift)),
            _ => 5,
        };
        var origin = new Vector3(x, 64, 1);
        Assert.True(world.Raycast(origin, -Vector3.UnitY, 80, out RayHit raw, QueryFilter.StaticsOnly));
        Assert.Equal(PhysicsEvidenceStatus.Complete, world.RaycastStaticEvidence(lease, origin, -Vector3.UnitY, 80,
            out var evidence, out int leaf, out int feature));
        Assert.Equal(target, raw.Body);
        Assert.Equal(raw, evidence);
        Assert.Equal(0, leaf);
        Assert.Equal(triangle, feature);
        if (triangle == 1)
        {
            Assert.Equal(Vector3.UnitY, raw.Normal);
            Assert.True(raw.Point.Y > 0 && raw.Distance < origin.Y);
        }
        else
        {
            Assert.True(raw.Normal.Y < MathF.Sqrt(0.5f));
        }
    }

    [Theory, Trait("Category", "Native")]
    [Trait("Issue", "2141")]
    [InlineData(1f, 0f, false, false)]
    [InlineData(1f, 1f, false, false)]
    [InlineData(1f, -1f, true, false)]
    [InlineData(5f, 0f, false, true)]
    public void RawAndEvidenceRaysReportTheTopFaceAtItsBoundary(float x, float z, bool turned, bool compound)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var box = new BoxShape(new Vector3(1, 0.6f, turned ? 2 : 1));
        PhysicsShape shape = compound
            ? new CompoundShape([new(box, Pose.At(new(-4, 0, 0))), new(box, Pose.At(new(4, 0, 0)))])
            : box;
        const float turn = 0.70710677f;
        var pose = turned ? new Pose(Vector3.Zero, new Quaternion(0, turn, 0, turn)) : Pose.Identity;
        StaticHandle target = world.AddStatic(shape, pose);
        var origin = new Vector3(x, 40, z);

        Assert.True(world.Raycast(origin, -Vector3.UnitY, 80, out RayHit raw, QueryFilter.StaticsOnly));
        using var lease = world.AcquireQueryReadLease();
        Assert.Equal(PhysicsEvidenceStatus.Complete, world.RaycastStaticEvidence(lease, origin, -Vector3.UnitY, 80,
            out var evidence, out int leaf));
        Assert.Equal(target, raw.Body);
        Assert.Equal(raw, evidence);
        Assert.Equal(compound ? 1 : 0, leaf);
        Assert.Equal(Vector3.UnitY, raw.Normal);
    }
}
