using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

[Trait("Issue", "2086")]
public sealed class JoltProofReuseTransitionTests
{
    [Theory, Trait("Category", "Native")]
    [InlineData("box")]
    [InlineData("segment")]
    [InlineData("hull")]
    public void ChangedSweepTopologyMatchesTheColdPlacement(string family)
    {
        var turn = new Pose(Vector3.Zero, new Quaternion(0, 0, 1, 0));
        PhysicsShape large, small;
        Pose first, second;
        switch (family)
        {
            case "box":
                large = new BoxShape(new(0.5f));
                small = new BoxShape(new(0.25f));
                first = second = turn;
                break;
            case "segment":
                large = new CapsuleShape(0.5f, 2);
                small = new CylinderShape(0.25f, 1);
                first = Pose.Identity;
                second = Pose.At(new(0, -0.5f, 0));
                break;
            default:
                large = new ConvexHullShape([
                    new(-.5f, -.5f, -.5f), new(.5f, -.5f, -.5f), new(-.5f, .5f, -.5f), new(.5f, .5f, -.5f),
                    new(-.5f, -.5f, .5f), new(.5f, -.5f, .5f), new(-.5f, .5f, .5f), new(.5f, .5f, .5f),
                ]);
                small = new ConvexHullShape([new(-.25f, -.25f, -.25f), new(.25f, -.25f, -.25f),
                    new(-.25f, .25f, -.25f), new(-.25f, -.25f, .25f)]);
                first = second = Pose.Identity;
                break;
        }

        using var warm = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        using var cold = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var original = warm.AddStatic(large, first);
        var initial = Sweep(warm);
        warm.RemoveStatic(original);
        warm.AddStatic(small, second);
        cold.AddStatic(small, second);

        var reference = Sweep(cold);
        var changed = Sweep(warm);

        Assert.Equal(CapsuleSweepStatus.Hit, initial.Status);
        Assert.Equal(CapsuleSweepStatus.Hit, reference.Status);
        Assert.NotEqual(initial.ImpactDistance, reference.ImpactDistance);
        Assert.Equal(reference, changed);

        static CapsuleSweepResult Sweep(JoltPhysicsWorld world) =>
            world.SweepCapsuleCertified(new CapsuleQueryDimensions(.25f, 0), Pose.At(new(-2, -.125f, -.125f)),
                new(4, 0, 0), QueryFilter.StaticsOnly);
    }

    [Fact, Trait("Category", "Native")]
    public void SmallerFeaturePublishesOnlyItsOwnFacesAndAuthoredAddresses()
    {
        using var warm = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        using var cold = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var box = new BoxShape(new(0.5f));
        StaticHandle owner = warm.AddStatic(box, Pose.Identity), coldOwner = cold.AddStatic(box, Pose.Identity);
        using var warmLease = warm.AcquireQueryReadLease();
        using var coldLease = cold.AcquireQueryReadLease();
        var large = Read(warm, warmLease, owner, new(.625f, 0, .71875f));
        Assert.Equal(CapsuleFeatureStatus.Complete, large.Result.Status);
        Assert.Equal(2, large.Result.Written);

        var small = Read(warm, warmLease, owner, new(.125f, .7578125f, .125f));
        var reference = Read(cold, coldLease, coldOwner, new(.125f, .7578125f, .125f));

        Assert.Equal(CapsuleFeatureStatus.Complete, reference.Result.Status);
        Assert.Equal(1, reference.Result.Written);
        Assert.Equal(reference.Result.Status, small.Result.Status);
        Assert.Equal(reference.Result.FeatureId, small.Result.FeatureId);
        Assert.Equal(reference.Result.GeometryPoint, small.Result.GeometryPoint);
        Assert.Equal(reference.Selected, small.Selected);
        Assert.Equal(reference.Faces, small.Faces);
        Assert.Equal(reference.Authored, small.Authored);

        static (CapsuleFeatureResult Result, CapsuleIncidentFace[] Faces, int Selected, int[] Authored) Read(
            IAuthoredSupportQueries queries, IPhysicsQueryLease lease, StaticHandle target, Vector3 probe)
        {
            var faces = new CapsuleIncidentFace[8];
            Array.Fill(faces, default(CapsuleIncidentFace) with { FaceId = -13 });
            var authored = new int[8];
            Array.Fill(authored, -17);
            var result = queries.QueryCapsuleFeature(lease, target, new CapsuleShape(.25f, 0), Pose.At(probe),
                .01f, faces, QueryFilter.StaticsOnly, out int selected, authored);
            return (result, faces, selected, authored);
        }
    }

    [Fact, Trait("Category", "Native")]
    public void SmallerNeighborhoodPublishesOnlyItsOwnRowsAndJoins()
    {
        using var warm = MakeNeighborhoodWorld();
        using var cold = MakeNeighborhoodWorld();
        using var warmLease = warm.AcquireQueryReadLease();
        using var coldLease = cold.AcquireQueryReadLease();
        var large = Read(warm, warmLease, 0);
        Assert.Equal(CapsuleFeatureStatus.Complete, large.Result.Status);
        Assert.Equal(4, large.Result.Elements);
        Assert.NotEqual(0UL, large.Joins[0]);

        var small = Read(warm, warmLease, -0.5f);
        var reference = Read(cold, coldLease, -0.5f);

        Assert.Equal(CapsuleFeatureStatus.Complete, reference.Result.Status);
        Assert.Equal(1, reference.Result.Elements);
        Assert.Equal(reference.Result.Status, small.Result.Status);
        Assert.Equal(reference.Result.Elements, small.Result.Elements);
        Assert.Equal(reference.Elements, small.Elements);
        Assert.Equal(reference.Joins, small.Joins);
        Assert.Equal(reference.Authored, small.Authored);

        static JoltPhysicsWorld MakeNeighborhoodWorld()
        {
            var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
            var box = new BoxShape(new(.5f, .25f, .5f));
            world.AddStatic(box, Pose.At(new(-.5f, -.25f, 0)));
            world.AddStatic(box, Pose.At(new(.5f, -.25f, 0)));
            return world;
        }

        static (SupportNeighborhoodResult Result, SupportElement[] Elements, ulong[] Joins, int[] Authored) Read(
            IAuthoredSupportQueries queries, IPhysicsQueryLease lease, float x)
        {
            var elements = new SupportElement[8];
            Array.Fill(elements, default(SupportElement) with { ElementId = -13 });
            var joins = new ulong[8];
            Array.Fill(joins, ulong.MaxValue);
            var authored = new int[8];
            Array.Fill(authored, -17);
            var result = queries.QuerySupportNeighborhood(lease, new CapsuleShape(.25f, .5f),
                Pose.At(new(x, .5078125f, 0)), .01f, elements, joins, QueryFilter.StaticsOnly, authored);
            return (result, elements, joins, authored);
        }
    }

    [Fact, Trait("Category", "Native")]
    public void UncachedFootprintSwitchesFaceFamiliesAfterARefusal()
    {
        using var warm = MakeFootprintWorld();
        using var coldPair = MakeFootprintWorld();
        using var coldSingle = MakeFootprintWorld();
        using var coldBoxes = MakeFootprintWorld();
        using var warmLease = warm.AcquireQueryReadLease();
        using var pairLease = coldPair.AcquireQueryReadLease();
        using var singleLease = coldSingle.AcquireQueryReadLease();
        using var boxesLease = coldBoxes.AcquireQueryReadLease();

        var bothTriangles = Request(-3);
        var oneTriangle = Request(-2.5f);
        var boxes = Request(3);
        var refused = warm.QuerySupportFootprint(warmLease, bothTriangles, [], [], QueryFilter.DynamicsOnly);
        Assert.Equal(CapsuleFeatureStatus.CapacityExceeded, refused.Status);
        Assert.True(refused.RequiredElements > 1);

        Compare(Read(coldBoxes, boxesLease, boxes), Read(warm, warmLease, boxes), joined: true);

        var meshPair = Read(warm, warmLease, bothTriangles);
        Assert.Equal(2, meshPair.Result.Members);
        Compare(Read(coldPair, pairLease, bothTriangles), meshPair, joined: true);

        var smaller = Read(warm, warmLease, oneTriangle);
        Assert.Equal(1, smaller.Result.Members);
        Assert.True(smaller.Result.Members < refused.RequiredElements);
        Compare(Read(coldSingle, singleLease, oneTriangle), smaller, joined: false);

        static void Compare((SupportFootprintResult Result, SupportFootprintMember[] Members, ulong[] Joins) cold,
            (SupportFootprintResult Result, SupportFootprintMember[] Members, ulong[] Joins) warm, bool joined)
        {
            Assert.Equal(CapsuleFeatureStatus.Complete, cold.Result.Status);
            Assert.True(cold.Result.Witnesses > 0);
            Assert.Equal(joined, (cold.Joins[0] & 2UL) != 0);
            Assert.Equal((cold.Result.Status, cold.Result.Members, cold.Result.Witnesses, cold.Result.AxisVerdict, cold.Result.FootVerdict),
                (warm.Result.Status, warm.Result.Members, warm.Result.Witnesses, warm.Result.AxisVerdict, warm.Result.FootVerdict));
            Assert.Equal(cold.Members, warm.Members);
            Assert.Equal(cold.Joins, warm.Joins);
        }

        static JoltPhysicsWorld MakeFootprintWorld()
        {
            var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
            var fixedMotion = new DynamicBodyDescription(0);
            var mesh = new TriangleMeshShape([new(-1, 0, 0), new(0, 0, -1), new(0, 0, 1), new(1, 0, 0)],
                [0, 1, 2, 1, 3, 2]);
            world.AddDynamic(mesh, Pose.At(new(-3, 0, 0)), fixedMotion);
            var box = new BoxShape(new(.5f, .25f, .75f));
            world.AddDynamic(box, Pose.At(new(2.5f, -.5f, 0)), fixedMotion);
            world.AddDynamic(box, Pose.At(new(3.5f, -.5f, 0)), fixedMotion);
            return world;
        }

        static SupportFootprintRequest Request(float x)
        {
            var capsule = new CapsuleShape(.25f, .01f);
            var proposal = new SupportFootprintProposal(capsule, Pose.At(new(x, .9f, 0)), 2);
            return new(new(x, 0), .25f, -1, 1, .8f, .0001f, proposal, proposal);
        }

        static (SupportFootprintResult Result, SupportFootprintMember[] Members, ulong[] Joins) Read(
            JoltPhysicsWorld world, IPhysicsQueryLease lease, SupportFootprintRequest request)
        {
            var members = new SupportFootprintMember[8];
            var joins = new ulong[8];
            Array.Fill(members, default(SupportFootprintMember) with { ElementId = -13 });
            Array.Fill(joins, ulong.MaxValue);
            var result = world.QuerySupportFootprint(lease, request, members, joins, QueryFilter.DynamicsOnly);
            return (result, members, joins);
        }
    }
}
