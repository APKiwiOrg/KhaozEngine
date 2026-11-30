using System;
using System.Linq;
using System.Numerics;
using JoltSpike.Cost;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;
using KhaozEngine.Physics.Jolt;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class JoltCandidateIndexTests
{
    [Theory]
    [InlineData("tile")]
    [InlineData("active-dynamics")]
    public void CostRecipeQueriesKeepLinearAdmissionOnTheLivePublication(string scenario)
    {
        var recipe = PhysicsCostRecipe.Read(CostFixtures.PathFor("physics-ticks.json"));
        Assert.Contains(scenario, recipe.Cases);
        var scene = new PhysicsCostScene(recipe, tile: scenario == "tile");
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { WorkerMode = JoltWorkerMode.Pool });
        scene.Install(world);
        scene.Validate(scene.Replay(world, PhysicsCostTickInput.At(0)), 0);
        var starts = scene.Agents.Select(agent => agent.Position.X).ToArray();
        var body = scene.Bodies[0];
        var earlier = Assert.Single(world.ReadCompletedLeafBounds().ToArray(), row => row.logical_id == (ulong)body.Value);

        var sample = PhysicsCostTickInput.At(1);
        scene.ApplyCommands(world, sample);
        world.Step(scene.TickSeconds);
        var later = Assert.Single(world.ReadCompletedLeafBounds().ToArray(), row => row.logical_id == (ulong)body.Value);
        Assert.True(later.minimum.y < earlier.minimum.y);
        Vector3 point = (JoltPhysicsWorld.Vector(later.minimum) + JoltPhysicsWorld.Vector(later.maximum)) * .5f;
        point.Y = later.minimum.y;
        PhysicsAabb boundary = new(point, point);
        Assert.False(new PhysicsAabb(JoltPhysicsWorld.Vector(earlier.minimum),
            JoltPhysicsWorld.Vector(earlier.maximum)).Intersects(boundary));

        var meter = new JoltCostQueryMeter(world);
        meter.Reset();
        int audits = 0;
        bool atBoundary = false;
        var previous = PhysicsCandidateIndex.ExchangeAudit((installed, indexed, actual, linear) =>
        {
            audits++;
            Assert.True(indexed);
            AssertAdmission(installed, actual, linear);
            if (!atBoundary) return;
            Assert.Equal(1, linear.Required);
            if (linear.Status == PhysicsEvidenceStatus.Complete)
                Assert.Equal(body.Value, installed[linear.Ordinals[0]].LogicalBodyId);
        });
        try
        {
            Assert.Equal(recipe.ManagedAgents, scene.AdvanceAgents(meter, sample.Heading));
            Assert.Equal(new JoltCostQueryMeter.QueryCounts(16, 16, 16, 8), meter.Counts);
            Assert.Equal(meter.Counts.Footprints, meter.DistinctProposalPaths);
            Assert.Equal(meter.Counts.Footprints, audits);
            Assert.True(meter.CompleteFootprints);
            for (int i = 0; i < starts.Length; i++)
                Assert.True(scene.Agents[i].Position.X > starts[i]);

            atBoundary = true;
            using var lease = world.AcquireQueryReadLease();
            Span<int> candidates = stackalloc int[scene.Statics.Length + scene.Bodies.Length];
            Assert.Equal(PhysicsEvidenceStatus.Complete, world.CollectLiveCandidatesForTests(lease, boundary,
                QueryFilter.DynamicsOnly, candidates, out int required));
            Assert.Equal(1, required);
            Assert.Equal(PhysicsEvidenceStatus.CapacityExceeded, world.CollectLiveCandidatesForTests(lease, boundary,
                QueryFilter.DynamicsOnly, Span<int>.Empty, out required));
            Assert.Equal(1, required);
            atBoundary = false;
            Span<int> shortDestination = stackalloc int[] { -1 };
            var sceneBounds = new PhysicsAabb(new(-16), new(64));
            Assert.Equal(PhysicsEvidenceStatus.CapacityExceeded, world.CollectLiveCandidatesForTests(lease, sceneBounds,
                QueryFilter.StaticsOnly, shortDestination, out required));
            Assert.Equal(scene.Statics.Length, required);
            Assert.Equal(-1, shortDestination[0]);
            Assert.Equal(meter.Counts.Footprints + 3, audits);
        }
        finally { PhysicsCandidateIndex.ExchangeAudit(previous); }
    }

    [Fact]
    public void CertifiedRayAndFeatureUseLinearAdmissionForUnboundedSelections()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var box = new BoxShape(new(1, .5f, 1));
        var floor = world.AddStatic(box, Pose.At(new(0, -.5f, 0)));
        world.AddStatic(box, Pose.At(new(3, -.5f, 0)));
        world.AddStatic(box, Pose.At(new(-3, -.5f, 0)));
        using var lease = world.AcquireQueryReadLease();
        int audits = 0;
        var previous = PhysicsCandidateIndex.ExchangeAudit((installed, indexed, actual, linear) =>
        {
            audits++;
            Assert.Equal(3, installed.Length);
            Assert.False(indexed);
            AssertAdmission(installed, actual, linear);
        });
        try
        {
            Assert.Equal(PhysicsEvidenceStatus.Complete, world.RaycastStaticEvidence(lease, Vector3.UnitY,
                -Vector3.UnitY, 2, out var hit, out _));
            Assert.Equal(floor, hit?.Body);
            Assert.Equal(1, audits);

            Span<CapsuleIncidentFace> faces = stackalloc CapsuleIncidentFace[8];
            var feature = world.QueryCapsuleFeature(lease, floor, new CapsuleShape(.25f, .5f),
                Pose.At(new(0, .5f, 0)), .001f, faces, QueryFilter.StaticsOnly);
            Assert.Equal(CapsuleFeatureStatus.Complete, feature.Status);
            Assert.Equal(floor, feature.Target);
            Assert.Equal(2, audits);
        }
        finally { PhysicsCandidateIndex.ExchangeAudit(previous); }
    }

    [Fact]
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

    [Fact]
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
