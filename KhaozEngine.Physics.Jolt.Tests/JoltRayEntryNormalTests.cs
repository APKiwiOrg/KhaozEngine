using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class JoltRayEntryNormalTests
{
    [NativeTheory]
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
