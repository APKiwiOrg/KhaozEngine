using System;
using System.Linq;
using System.Numerics;
using System.Threading;
using KhaozEngine.Locomotion;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Locomotion.Contacts;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public partial class SupportFootprintTests
{
    [Fact, Trait("Category", "Native")]
    [Trait("Category", "NativePhysics")]
    public void SameGenerationRootPoseBitsRekeyTheJoltWorldForm()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        var position = new Vector3(0, -0.25f, 0);
        var owner = world.AddStatic(new BoxShape(new(1, 0.25f, 1)), Pose.At(position));
        var native = Assert.Single(world.CopyLiveLeafBounds());
        Assert.Equal(0, BitConverter.SingleToInt32Bits(native.pose.position.x));
        var bounds = new PhysicsAabb(new(native.minimum.x, native.minimum.y, native.minimum.z),
            new(native.maximum.x, native.maximum.y, native.maximum.z));
        var request = Request();
        var initial = ReadJoltForm(world, owner, request);
        Assert.Equal(initial.Publication, ReadJoltForm(world, owner, request).Publication);
        AssertJoltAxisHeight(initial, 0);

        var signedZero = Pose.At(position with { X = -0f });
        Assert.True(world.ReplaceProofPlacementForTests(owner, 0, signedZero, bounds));
        var rekeyed = ReadJoltForm(world, owner, request);
        AssertSameJoltFootprint(initial, rekeyed);
        AssertReplacedJoltForm(initial, rekeyed);

        var offset = new Vector3(0, -0.125f, 0);
        Assert.True(world.ReplaceProofPlacementForTests(owner, 0, Pose.At(position + offset),
            new(bounds.Lower + offset, bounds.Upper + offset)));
        var moved = ReadJoltForm(world, owner, request);
        AssertJoltAxisHeight(moved, -0.125);
        AssertReplacedJoltForm(rekeyed, moved);
        Assert.Equal(moved.Publication, ReadJoltForm(world, owner, request).Publication);
        var after = Assert.Single(world.CopyLiveLeafBounds());
        Assert.Equal(native.shape, after.shape);
        Assert.Equal(native.generation, after.generation);
    }

    [Fact, Trait("Category", "Native")]
    [Trait("Category", "NativePhysics")]
    public void SameGenerationChildPoseRekeysOnlyThatJoltWorldForm()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        var basePose = Pose.At(new(0, -0.0625f, 0));
        var box = new BoxShape(new(0.25f, 0.0625f, 0.25f));
        var platePose = Pose.At(new(0, 0.0625f, 0));
        var owner = world.AddStatic(new CompoundShape([
            new(box, basePose),
            new(box, platePose),
        ]), Pose.Identity);
        var request = Request();
        var initial = ReadJoltForm(world, owner, request, leaf: 1);
        var sibling = ReadJoltForm(world, owner, request);
        AssertJoltAxisHeight(initial, 0.125);
        var native = world.CopyLiveLeafBounds().Single(row => row.leaf_id == 1);
        var offset = new Vector3(0, -0.0625f, 0);
        var bounds = new PhysicsAabb(new Vector3(native.minimum.x, native.minimum.y, native.minimum.z) + offset,
            new Vector3(native.maximum.x, native.maximum.y, native.maximum.z) + offset);

        Assert.True(world.ReplaceProofPlacementForTests(owner, 1,
            platePose with { Position = platePose.Position + offset }, bounds));
        var lowered = ReadJoltForm(world, owner, request, leaf: 1);
        AssertJoltAxisHeight(lowered, 0.0625);
        AssertReplacedJoltForm(initial, lowered);
        Assert.Equal(sibling.Publication, ReadJoltForm(world, owner, request).Publication);
        Assert.Equal(lowered.Publication, ReadJoltForm(world, owner, request, leaf: 1).Publication);
        var after = world.CopyLiveLeafBounds().Single(row => row.leaf_id == 1);
        Assert.Equal(native.shape, after.shape);
        Assert.Equal(native.generation, after.generation);
    }

    [Fact, Trait("Category", "Native")]
    [Trait("Category", "NativePhysics")]
    public void ConcurrentJoltReadersShareOneWorldForm()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        var owner = world.AddStatic(new SphereShape(0.25f), Pose.At(new(0, -0.25f, 0)));
        var request = Request();
        using var barrier = new Barrier(3);
        using var reader = new ThreadLocal<int>();
        var copies = new JoltFootprintCompletion?[3];
        var results = new JoltFormRead[3];
        world.ObserveFootprintForTests = new((_, entering, completion) =>
        {
            if (entering) BoundedThread.Arrive(barrier);
            else copies[reader.Value] = completion;
        }, owner);

        var threads = Enumerable.Range(0, 3).Select(index => BoundedThread.Start(() =>
        {
            reader.Value = index;
            using var lease = world.AcquireQueryReadLease();
            results[index] = ReadJoltFootprint(world, lease, request);
        })).ToArray();
        foreach (var thread in threads) thread.Join();

        var first = Assert.IsType<JoltFootprintCompletion>(copies[0]);
        var publication = Assert.IsType<JoltFootprintPublication>(first.Publication);
        var warm = ReadJoltForm(world, owner, request);
        Assert.Equal(publication, warm.Publication);
        for (int i = 0; i < copies.Length; i++)
        {
            var completed = Assert.IsType<JoltFootprintCompletion>(copies[i]);
            Assert.Equal(publication, completed.Publication);
            Assert.Equal(CapsuleFeatureStatus.Complete, completed.CurvedWork.FootprintStatus);
            Assert.Equal(SupportCurvedWorkFailure.None, completed.CurvedWork.Failure);
            Assert.Equal(completed.CurvedWork.Consumed, SupportCurvedWorkTests.Sum(completed.CurvedWork));
            AssertSameJoltFootprint(warm, results[i]);
        }
    }

    [Fact, Trait("Category", "Native")]
    [Trait("Category", "NativePhysics")]
    public void ObservedJoltBuildPublishesFirstWins()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        var owner = world.AddStatic(new BoxShape(new(1, 0.25f, 1)), Pose.At(new(0, -0.25f, 0)));
        var request = Request();
        JoltFormRead? nested = null;
        JoltFormRead outer;
        using (var lease = world.AcquireQueryReadLease())
        {
            JoltFootprintCompletion? outerCopy = null, innerCopy = null;
            bool nesting = false;
            world.ObserveFootprintForTests = new((_, entering, completion) =>
            {
                if (entering) return;
                if (nesting) innerCopy = completion;
                else outerCopy = completion;
            }, owner);
            var prior = ContactAllocationDiagnostics.Exchange((phase, entering) =>
            {
                if (!entering || phase != ContactAllocationPhase.RepresentedSupportCapture || nesting || nested.HasValue)
                    return;
                nesting = true;
                try { nested = ReadJoltFootprint(world, lease, request); }
                finally { nesting = false; }
            });
            try { outer = ReadJoltFootprint(world, lease, request); }
            finally { ContactAllocationDiagnostics.Exchange(prior); }
            var first = Assert.IsType<JoltFootprintCompletion>(innerCopy);
            var second = Assert.IsType<JoltFootprintCompletion>(outerCopy);
            Assert.NotNull(first.Publication);
            Assert.Equal(first.Publication, second.Publication);
            Assert.Equal(first.CurvedWork, second.CurvedWork);
            Assert.Equal(lease.GeometryGeneration, first.Publication.Value.Generation);
            outer = outer with { Publication = first.Publication };
        }

        AssertSameJoltFootprint(outer, nested!.Value);
        AssertJoltAxisHeight(outer, 0);
        var warm = ReadJoltForm(world, owner, request);
        Assert.Equal(outer.Publication, warm.Publication);
        AssertSameJoltFootprint(outer, warm);
    }

    static JoltFormRead ReadJoltForm(JoltPhysicsWorld world, StaticHandle owner,
        SupportFootprintRequest request, int leaf = 0)
    {
        JoltFootprintCompletion? completed = null;
        world.ObserveFootprintForTests = new((_, entering, snapshot) =>
        {
            if (!entering) completed = snapshot;
        }, owner, leaf);
        try
        {
            using var lease = world.AcquireQueryReadLease();
            var payload = ReadJoltFootprint(world, lease, request);
            var publication = Assert.IsType<JoltFootprintPublication>(completed!.Value.Publication);
            Assert.Equal(lease.GeometryGeneration, publication.Generation);
            return payload with { Publication = publication };
        }
        finally { world.ObserveFootprintForTests = null; }
    }

    static JoltFormRead ReadJoltFootprint(JoltPhysicsWorld world, IPhysicsQueryLease lease, SupportFootprintRequest request)
    {
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        var result = world.QuerySupportFootprint(lease, request, members, joins);
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        return new(result, members[..result.Members], joins[..(result.Members * result.JoinWordsPerRow)]);
    }

    static void AssertReplacedJoltForm(JoltFormRead before, JoltFormRead after)
    {
        var prior = before.Publication!.Value;
        var current = after.Publication!.Value;
        Assert.Equal(prior.Generation, current.Generation);
        Assert.True(current.PlacementVersion > prior.PlacementVersion);
        Assert.NotEqual(prior.FormIdentity, current.FormIdentity);
    }

    static void AssertJoltAxisHeight(JoltFormRead footprint, double height)
    {
        var verdict = footprint.Result.AxisVerdict;
        Assert.Equal(SupportProposalStatus.Contact, verdict.Status);
        Assert.InRange(height, verdict.LowestLower, verdict.LowestUpper);
    }

    static void AssertSameJoltFootprint(JoltFormRead expected, JoltFormRead actual)
    {
        Assert.Equal(expected.Result.AxisVerdict, actual.Result.AxisVerdict);
        Assert.Equal(expected.Result.FootVerdict, actual.Result.FootVerdict);
        Assert.Equal(expected.Result.Witnesses, actual.Result.Witnesses);
        Assert.Equal(expected.Members, actual.Members);
        Assert.Equal(expected.Joins, actual.Joins);
    }

    readonly record struct JoltFormRead(SupportFootprintResult Result, SupportFootprintMember[] Members,
        ulong[] Joins, JoltFootprintPublication? Publication = null);
}
