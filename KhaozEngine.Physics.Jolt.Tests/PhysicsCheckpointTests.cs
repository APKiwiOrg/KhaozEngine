using System;
using System.IO;
using System.Linq;
using System.Numerics;
using JoltSpike.Trace;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class PhysicsCheckpointTests
{
    [Fact]
    public void CheckpointRestoresTopologyAndContinuesCanonicalTicks()
    {
        using var fixture = File.OpenRead(Path.Combine(System.AppContext.BaseDirectory, "ordered-world.bin"));
        var operations = PhysicsFixtureStream.Read(fixture);
        TraceFile expected = FixtureRunner.Run(operations, JoltWorkerMode.Single);
        TraceFile actual = FixtureRunner.Run(operations, JoltWorkerMode.Single, restoreTick: 32);
        Assert.NotEmpty(expected.Ticks);
        Assert.Null(CanonicalTickFields.FirstDifference(expected, actual));
        Assert.Equal(expected.Ticks.Length, actual.Ticks.Length);
        foreach (var (a, b) in expected.Ticks.Zip(actual.Ticks))
            Assert.Equal(a.Hash, b.Hash);
    }

    [Fact]
    public void TraceDiffNamesFirstChangedScalar()
    {
        PhysicsTickRecord first = new(12, [new("body[4].linear.x", 0x3f800000)]);
        PhysicsTickRecord changed = new(12, [new("body[4].linear.x", 0x40000000)]);
        var expected = new TraceFile([first]);
        var actual = new TraceFile([changed]);

        Assert.Equal(new TraceDifference(12, "body[4].linear.x", 0x3f800000, 0x40000000),
            CanonicalTickFields.FirstDifference(expected, actual));
        Assert.False(CanonicalTickFields.Hash(first).AsSpan().SequenceEqual(CanonicalTickFields.Hash(changed)));
    }

    [Fact]
    public void RestoreRetainsTheOuterFeatureMapAndProofRefusalForAPartitionedHull()
    {
        const int sides = 130;
        var points = new Vector3[sides * 2];
        for (int index = 0; index < sides; index++)
        {
            float angle = index * (2 * MathF.PI / sides);
            float y = 8 * MathF.Cos(angle), z = 8 * MathF.Sin(angle);
            points[2 * index] = new(-1, y, z);
            points[2 * index + 1] = new(1, y, z);
        }

        using var source = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        StaticHandle body = source.AddStatic(new ConvexHullShape(points), Pose.Identity);
        var installed = Assert.Single(source.CopyLiveLeafBounds());
        using var restored = JoltPhysicsWorld.Restore(source.ReadCheckpoint());
        var rebound = Assert.Single(restored.CopyLiveLeafBounds());
        Assert.NotEqual(installed.shape, rebound.shape);
        Assert.Equal(installed.logical_id, rebound.logical_id);
        Assert.Equal(installed.generation, rebound.generation);
        Assert.Equal(installed.leaf_id, rebound.leaf_id);
        var faces = source.CopyShapeFaces(installed.shape);
        Assert.NotEmpty(faces);
        Assert.Equal(faces, restored.CopyShapeFaces(rebound.shape));

        Vector3 start = new(-3, 0.25f, 0.125f);
        Assert.True(restored.Raycast(start, Vector3.UnitX, 5, out var hit));
        Assert.Equal(body, hit.Body);
        var probe = new CapsuleShape(0.25f, 0.5f);
        Assert.Equal(CapsuleSweepStatus.Unresolved,
            restored.SweepCapsuleCertified(probe, Pose.At(start), 5 * Vector3.UnitX).Status);
        using var selected = restored.CreateQueryViewExcludingStatics([body]);
        Assert.Equal(CapsuleSweepStatus.Clear,
            ((IPhysicsCapsuleGeometryQueries)selected).SweepCapsuleCertified(probe, Pose.At(start), 5 * Vector3.UnitX).Status);
    }

    [Fact]
    public void RestoreRejectsManagedMetadataCorruption()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var checkpoint = world.ReadCheckpoint();
        checkpoint[^1] ^= 1;

        var failure = Assert.Throws<PhysicsCheckpointException>(() => JoltPhysicsWorld.Restore(checkpoint));
        Assert.Equal(PhysicsCheckpointFailure.Corrupt, failure.Reason);
    }
}
