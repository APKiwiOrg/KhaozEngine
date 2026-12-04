using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

[Collection("AllocSensitive")]
public sealed class JoltStaticEvidenceAllocationTests
{
    [NativeTheory]
    [InlineData("empty", 0)]
    [InlineData("mesh", 2)]
    [InlineData("box", 6)]
    public void WarmCaptureStagesTheCompleteVisitorPayload(string scene, int expected)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        if (scene == "mesh")
            world.AddStatic(new TriangleMeshShape([Vector3.Zero, Vector3.UnitX, Vector3.UnitZ, Vector3.UnitX + Vector3.UnitZ],
                [0, 1, 2, 1, 3, 2]), Pose.Identity);
        if (scene == "box")
            world.AddStatic(new BoxShape(Vector3.One), Pose.Identity);
        using var view = (IPhysicsWorldQueryView)world.CreateQueryViewExcludingStatics([]);
        using var lease = ((IPhysicsQueryLeaseSource)view).AcquireQueryReadLease();
        var evidence = (IPhysicsStaticEvidence)view;
        var lower = new Vector3(-2);
        var upper = new Vector3(2);
        int visited = 0, vertices = 0;
        PhysicsEvidenceVisitor visitor = Visit;
        PhysicsEvidenceStatus status = default;
        Read();
        Assert.Equal(PhysicsEvidenceStatus.Complete, status);
        Assert.Equal(expected, visited);
        int prime = vertices;
        visited = vertices = 0;
        if (expected > 1)
        {
            Assert.Equal(PhysicsEvidenceStatus.CapacityExceeded, evidence.CaptureStaticEvidence(lease, lower, upper, 1, visitor));
            Assert.Equal(0, visited);
        }

        AllocationMeasurement.NoPerCallAllocation($"Static evidence {scene}", Read);

        Assert.Equal(PhysicsEvidenceStatus.Complete, status);
        Assert.Equal(expected, visited);
        Assert.Equal(prime, vertices);

        void Read() => status = evidence.CaptureStaticEvidence(lease, lower, upper, 16, visitor);

        bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> points)
        {
            visited++;
            vertices += points.Length;
            return true;
        }
    }
}
