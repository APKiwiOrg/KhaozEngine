using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

[Collection("AllocSensitive")]
[Trait("Issue", "2086")]
public sealed class JoltDenseFootprintTests
{
    [Fact, Trait("Category", "Native")]
    public void CapacityRefusalReleasesDenseProposalPolygons()
    {
        // Stay within the query candidate budget so this scene reaches the footprint output limit.
        var options = JoltWorldOptions.Default with { BodyCapacity = 4_096 };
        using var world = JoltPhysicsWorld.Create(options);
        var box = new BoxShape(new(1, .5f, 1));
        for (int i = 0; i < options.BodyCapacity; i++)
            world.AddStatic(box, Pose.At(new(0, -.5f, 0)));

        using var lease = world.AcquireQueryReadLease();
        var capsule = new CapsuleShape(.25f, .01f);
        var proposal = new SupportFootprintProposal(capsule, Pose.At(new(0, .9f, 0)), 2);
        var request = new SupportFootprintRequest(Vector2.Zero, .25f, -1, 1, .8f, .0001f, proposal, proposal);
        var sentinel = default(SupportFootprintMember) with { ElementId = -1 };
        var members = new SupportFootprintMember[SupportFootprintResult.MaximumElements];
        var joins = new ulong[members.Length * SupportFootprintResult.JoinWordsFor(members.Length)];
        Array.Fill(members, sentinel);
        Array.Fill(joins, ulong.MaxValue);
        var prime = world.QuerySupportFootprint(lease, request, members, joins, QueryFilter.StaticsOnly);
        Assert.Equal(CapsuleFeatureStatus.CapacityExceeded, prime.Status);
        Assert.InRange(world.RetainedFootprintPolygons, 0, SupportFootprintResult.MaximumElements);
        SupportFootprintResult result = default;
        AllocationMeasurement.NoPerCallAllocation("Dense footprint refusal", () =>
            result = world.QuerySupportFootprint(lease, request, members, joins, QueryFilter.StaticsOnly));

        Assert.Equal(CapsuleFeatureStatus.CapacityExceeded, result.Status);
        Assert.Equal(members.Length + 1, result.RequiredElements);
        Assert.All(members, member => Assert.Equal(sentinel, member));
        Assert.All(joins, word => Assert.Equal(ulong.MaxValue, word));
        Assert.InRange(world.RetainedFootprintPolygons, 0, SupportFootprintResult.MaximumElements);
    }

    [Fact, Trait("Category", "Native")]
    public void CapacityRefusalRetainsBoundedStorageOnAnUncachedKinematicMesh()
    {
        const int side = 16, stride = side + 1;
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var vertices = new Vector3[stride * stride];
        var indices = new int[side * side * 6];
        for (int z = 0; z < stride; z++)
            for (int x = 0; x < stride; x++)
                vertices[z * stride + x] = new((x - side / 2) / 64f, 0, (z - side / 2) / 64f);
        int next = 0;
        for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++)
            {
                int a = z * stride + x, b = a + 1, c = a + stride, d = c + 1;
                indices[next++] = a;
                indices[next++] = b;
                indices[next++] = c;
                indices[next++] = b;
                indices[next++] = d;
                indices[next++] = c;
            }
        world.AddDynamic(new TriangleMeshShape(vertices, indices), Pose.Identity, new DynamicBodyDescription(0));
        using var lease = world.AcquireQueryReadLease();
        var capsule = new CapsuleShape(.25f, .01f);
        var proposal = new SupportFootprintProposal(capsule, Pose.At(new(0, .9f, 0)), 2);
        var request = new SupportFootprintRequest(Vector2.Zero, .25f, -1, 1, .8f, .0001f, proposal, proposal);
        var members = new SupportFootprintMember[SupportFootprintResult.MaximumElements];
        var joins = new ulong[members.Length * SupportFootprintResult.JoinWordsFor(members.Length)];
        var sentinel = default(SupportFootprintMember) with { ElementId = -1 };
        Array.Fill(members, sentinel);
        Array.Fill(joins, ulong.MaxValue);

        var first = Read();
        Assert.Equal(CapsuleFeatureStatus.CapacityExceeded, first.Status);
        Assert.Equal(SupportFootprintResult.MaximumElements + 1, first.RequiredElements);
        SupportFootprintResult warm = default;
        AllocationMeasurement.NoPerCallAllocation("Dense kinematic footprint refusal", () => warm = Read());

        Assert.Equal(first, warm);
        Assert.All(members, member => Assert.Equal(sentinel, member));
        Assert.All(joins, word => Assert.Equal(ulong.MaxValue, word));
        Assert.InRange(world.RetainedFootprintPolygons, 0, SupportFootprintResult.MaximumElements);

        SupportFootprintResult Read() =>
            world.QuerySupportFootprint(lease, request, members, joins, QueryFilter.DynamicsOnly);
    }
}
