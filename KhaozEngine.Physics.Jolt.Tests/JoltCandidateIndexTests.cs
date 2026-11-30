using System;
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
    public void CostRecipeQueriesKeepLinearAdmissionAfterCaptureAndRefit(string scenario)
    {
        var recipe = PhysicsCostRecipe.Read(CostFixtures.PathFor("physics-ticks.json"));
        Assert.Contains(scenario, recipe.Cases);
        var scene = new PhysicsCostScene(recipe, tile: scenario == "tile");
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        scene.Install(world);
        world.Step(scene.TickSeconds);
        PhysicsEvidenceSnapshot first;
        using (var lease = world.AcquireQueryReadLease())
            first = world.ReadProofSnapshot(lease)!;
        world.Step(scene.TickSeconds);
        using var afterStep = world.AcquireQueryReadLease();
        var moved = world.ReadProofSnapshot(afterStep)!;

        foreach (var agent in scene.Agents)
        {
            var start = agent.Position + Vector3.UnitY;
            var probe = new CapsuleShape(PhysicsCostScene.Tuning.CapsuleRadius, .01f);
            var proposal = new SupportFootprintProposal(probe, Pose.At(start), 2);
            var request = new SupportFootprintRequest(new(start.X, start.Z), .25f, -.5f, .5f, .8f, .0001f,
                proposal, proposal);
            Assert.True(SupportFootprintBounds.TryCreate(request, out var bounds));
            PhysicsAabb aperture = new(bounds.Minimum, bounds.Maximum);
            AssertEquivalent(first, aperture, new(first.Generation, QueryFilter.StaticsOnly));
            AssertEquivalent(moved, aperture, new(moved.Generation, QueryFilter.StaticsOnly));
        }

        for (int i = 0; i < moved.Leaves.Length; i++)
        {
            ref readonly var leaf = ref moved.Leaves[i];
            if (!leaf.Dynamic) continue;
            var bounds = leaf.Bounds;
            Assert.True(bounds.Lower.Y < first.Leaves[i].Bounds.Lower.Y);
            var centre = (bounds.Lower + bounds.Upper) * .5f;
            var point = centre with { Y = bounds.Lower.Y };
            PhysicsAabb aperture = new(point, point);
            AssertEquivalent(first, aperture, new(first.Generation, QueryFilter.DynamicsOnly));
            AssertEquivalent(moved, aperture, new(moved.Generation, QueryFilter.DynamicsOnly));
        }

        AssertEquivalent(moved, PhysicsAabb.AllFinite, new(moved.Generation));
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
