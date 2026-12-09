using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class JoltCandidateIndexTests
{
    [Fact, Trait("Category", "Native")]
    public void LiveCandidateIndexIncludesTheNewCompletedBoundsAtTheirClosedEdge()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var box = new BoxShape(new(0.5f));
        world.AddStatic(box, Pose.At(new(-4, 0, 0)));
        world.AddStatic(box, Pose.At(new(4, 0, 0)));
        var body = world.AddDynamic(box, Pose.At(new(0, 2, 0)),
            new DynamicBodyDescription(1) { LinearVelocity = -Vector3.UnitY });
        world.Step(1f / 60);
        var earlier = Assert.Single(world.ReadCompletedLeafBounds().ToArray(), row => row.logical_id == (ulong)body.Value);
        world.Step(1f / 60);
        var later = Assert.Single(world.ReadCompletedLeafBounds().ToArray(), row => row.logical_id == (ulong)body.Value);
        Vector3 point = (JoltPhysicsWorld.Vector(later.minimum) + JoltPhysicsWorld.Vector(later.maximum)) * 0.5f;
        point.Y = later.minimum.y;
        var boundary = new PhysicsAabb(point, point);
        Assert.False(new PhysicsAabb(JoltPhysicsWorld.Vector(earlier.minimum),
            JoltPhysicsWorld.Vector(earlier.maximum)).Intersects(boundary));

        using var lease = world.AcquireQueryReadLease();
        int audits = 0;
        var previous = PhysicsCandidateIndex.ExchangeAudit((installed, indexed, actual, linear) =>
        {
            audits++;
            Assert.True(indexed);
            AssertAdmission(installed, actual, linear);
            if (actual.Status == PhysicsEvidenceStatus.Complete)
                Assert.Equal(body.Value, installed[actual.Ordinals[0]].LogicalBodyId);
        });
        try
        {
            Span<int> candidates = stackalloc int[3];
            Assert.Equal(PhysicsEvidenceStatus.Complete, world.CollectLiveCandidatesForTests(lease, boundary,
                QueryFilter.DynamicsOnly, candidates, out int required));
            Assert.Equal(1, required);
            Assert.Equal(PhysicsEvidenceStatus.CapacityExceeded, world.CollectLiveCandidatesForTests(lease, boundary,
                QueryFilter.DynamicsOnly, Span<int>.Empty, out required));
            Assert.Equal(1, required);
            Span<int> shortDestination = stackalloc int[] { -1 };
            Assert.Equal(PhysicsEvidenceStatus.CapacityExceeded, world.CollectLiveCandidatesForTests(lease,
                new(new(-8), new(8)), QueryFilter.StaticsOnly, shortDestination, out required));
            Assert.Equal(2, required);
            Assert.Equal(-1, shortDestination[0]);
            Assert.Equal(3, audits);
        }
        finally { PhysicsCandidateIndex.ExchangeAudit(previous); }
    }

    [Fact, Trait("Category", "Native")]
    public void UnboundedFeatureUsesLinearAdmissionWhileStaticRayResolvesTheHit()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var box = new BoxShape(new(1, .5f, 1));
        var floor = world.AddStatic(box, Pose.At(new(0, -.5f, 0)));
        world.AddStatic(box, Pose.At(new(3, -.5f, 0)));
        world.AddStatic(box, Pose.At(new(-3, -.5f, 0)));
        using var lease = world.AcquireQueryReadLease();
        Assert.Equal(PhysicsEvidenceStatus.Complete, world.RaycastStaticEvidence(lease, Vector3.UnitY,
            -Vector3.UnitY, 2, out var hit, out _));
        Assert.Equal(floor, hit?.Body);

        bool featureAudited = false;
        var previous = PhysicsCandidateIndex.ExchangeAudit((installed, indexed, actual, linear) =>
        {
            featureAudited = true;
            Assert.Equal(3, installed.Length);
            Assert.False(indexed);
            AssertAdmission(installed, actual, linear);
        });
        try
        {
            Span<CapsuleIncidentFace> faces = stackalloc CapsuleIncidentFace[8];
            var feature = world.QueryCapsuleFeature(lease, floor, new CapsuleShape(.25f, .5f),
                Pose.At(new(0, .5f, 0)), .001f, faces, QueryFilter.StaticsOnly);
            Assert.Equal(CapsuleFeatureStatus.Complete, feature.Status);
            Assert.Equal(floor, feature.Target);
            Assert.True(featureAudited);
        }
        finally { PhysicsCandidateIndex.ExchangeAudit(previous); }
    }

    [Fact, Trait("Category", "Native")]
    public void DisposalReleasesBothPublishedAndStagedIndexStorage()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        world.AddStatic(new BoxShape(Vector3.One), Pose.Identity);
        world.Step(1f / 60);
        Assert.True(world.ReservedProofIndexLeaves >= 2);

        world.Dispose();

        Assert.Equal(0, world.ReservedProofIndexLeaves);
    }

    private static void AssertAdmission(ReadOnlySpan<AdmittedColliderLeaf> installed,
        PhysicsCandidateAdmission actual, PhysicsCandidateAdmission linear)
    {
        Assert.Equal(linear.Status, actual.Status);
        Assert.Equal(linear.Required, actual.Required);
        Assert.Equal(linear.Ordinals.Length, actual.Ordinals.Length);
        for (int i = 0; i < linear.Ordinals.Length; i++)
            Assert.Equal(installed[linear.Ordinals[i]].Key, installed[actual.Ordinals[i]].Key);
    }

    [Fact, Trait("Category", "Native")]
    public void DistantUncertifiedLeafStillRefusesUnlessExcluded()
    {
        var shape = new BoxShape(Vector3.One);
        InstalledColliderLeaf[] leaves =
        [
            new(1, 0, 0, Pose.Identity, shape, default, new(-2), new(2), 0, true),
            new(2, 0, 0, Pose.At(new(10, 0, 0)), shape, default, new(8, -2, -2), new(12, 2, 2), 0, false),
        ];
        Assert.True(PhysicsEvidenceSnapshot.TryCreate(0, leaves, [leaves[0].Key, leaves[1].Key], out var snapshot));
        snapshot!.Index.Prepare();
        var query = new PhysicsAabb(new(-.5f), new(.5f));
        int[] admitted = [-1];
        Assert.Equal(PhysicsEvidenceStatus.Unresolved, snapshot.Index.Collect(query, new(0), admitted, out _));
        Assert.Equal(-1, admitted[0]);

        AssertEquivalent(snapshot, query, new(0, ExcludedStaticBodyIds: new[] { 2 }));
    }

    private static void AssertEquivalent(PhysicsEvidenceSnapshot snapshot, in PhysicsAabb aperture,
        in PhysicsSelection selection)
    {
        Assert.True(snapshot.Index.IsIndexed);
        int[] linear = new int[snapshot.Leaves.Length];
        int[] indexed = new int[linear.Length];
        var bounds = aperture;
        var selected = selection;
        Compare(linear, indexed);
        Compare(linear.AsSpan(0, Math.Min(1, linear.Length)), indexed.AsSpan(0, Math.Min(1, indexed.Length)));

        void Compare(Span<int> expected, Span<int> actual)
        {
            expected.Fill(-1);
            actual.Fill(-1);
            var reference = snapshot.Index.CollectLinear(bounds, selected, expected, out int required);
            var observed = snapshot.Index.Collect(bounds, selected, actual, out int count);
            Assert.Equal(reference, observed);
            Assert.Equal(required, count);
            Assert.Equal(expected.ToArray(), actual.ToArray());
        }
    }
}
