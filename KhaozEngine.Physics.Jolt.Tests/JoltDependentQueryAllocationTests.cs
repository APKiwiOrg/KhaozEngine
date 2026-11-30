using System;
using System.Numerics;
using JoltSpike.Cost;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

[CollectionDefinition("AllocSensitive", DisableParallelization = true)]
public sealed class AllocSensitiveCollection;

[Collection("AllocSensitive")]
public sealed class JoltDependentQueryAllocationTests
{
    [Theory]
    [InlineData("tile")]
    [InlineData("active-dynamics")]
    public void WarmCostRecipeTickDoesNotAllocate(string scenario)
    {
        var recipe = PhysicsCostRecipe.Read(CostFixtures.PathFor("physics-ticks.json"));
        Assert.Contains(scenario, recipe.Cases);
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { WorkerMode = JoltWorkerMode.Pool });
        var scene = new PhysicsCostScene(recipe, tile: scenario == "tile");
        scene.Install(world);
        using var capture = new SupportCaptureCounter();
        using var support = new JoltSupportWorkScope();
        scene.Validate(scene.Replay(world, PhysicsCostTickInput.At(0), PhysicsTickMeasure.Bytes), 0);

        Assert.Equal(scene.Statics.Length, capture.Count);
        capture.Count = 0;
        support.Reset();
        PhysicsReplayTick sample;
        using (AllocationRegion.Start(nameof(WarmCostRecipeTickDoesNotAllocate), 64 * 1024 * 1024))
            sample = scene.Replay(world, PhysicsCostTickInput.At(1), PhysicsTickMeasure.Bytes);

        scene.Validate(sample, 1);
        Assert.Equal(2ul, world.CompletedTick);
        Assert.All(scene.Agents, agent => Assert.True(agent.Position.X > 2));
        Assert.Equal(0, capture.Count);
        var work = support.Work;
        Assert.Equal(recipe.ManagedAgents * 2, work.Footprints);
        Assert.Equal(work.Footprints, work.CandidateScans);
        Assert.True(work.IndexedLeafVisits > 0 && work.IndexedLeafVisits < work.Footprints * scene.Statics.Length);
        Assert.Equal(work.Footprints, work.ProposalWalks);
        Assert.InRange(work.SourceWalks, 1, 39);
        Assert.InRange(work.ProposalHeightEvaluations, 1, 12 * work.SourceWalks);
        Assert.True(work.SharedFaceFacts > 0);
        Assert.True(sample.Phases.Total == 0, sample.Phases.ToString());
    }

    [Fact]
    public void InstalledFootprintFormsFollowRemovalAndRebase()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        using var capture = new SupportCaptureCounter();
        var floor = new BoxShape(new(1, .5f, 1));
        var removed = world.AddStatic(floor, Pose.At(new(0, -.5f, 0)));
        world.Step(1f / 60);
        Assert.Equal(1, capture.Count);

        world.RemoveStatic(removed);
        var installed = world.AddStatic(floor, Pose.At(new(1, -.5f, 0)));
        world.Step(1f / 60);
        Assert.Equal(2, capture.Count);

        var origin = new Vector3(8, 4, -8);
        world.Rebase(origin);
        Assert.Equal(3, capture.Count);
        using var lease = world.AcquireQueryReadLease();
        var probe = new CapsuleShape(.25f, .01f);
        var proposal = new SupportFootprintProposal(probe, Pose.At(new Vector3(1, .9f, 0) - origin), 2);
        var request = new SupportFootprintRequest(new Vector2(1 - origin.X, -origin.Z), .25f, -5, -3, .8f,
            .0001f, proposal, proposal);
        var members = new SupportFootprintMember[SupportFootprintResult.MaximumElements];
        var joins = new ulong[members.Length * SupportFootprintResult.JoinWordsFor(members.Length)];
        var hit = world.QuerySupportFootprint(lease, request, members, joins, QueryFilter.StaticsOnly);
        Assert.Equal(CapsuleFeatureStatus.Complete, hit.Status);
        Assert.True(hit.Witnesses > 0);
        Assert.Equal(installed, members[0].Static);
        Assert.Equal(3, capture.Count);

        using var reference = SupportReferenceEvaluation.Begin();
        Assert.Equal(hit, world.QuerySupportFootprint(lease, request, members, joins, QueryFilter.StaticsOnly));
        Assert.True(capture.Count > 3);
    }

    private sealed class SupportCaptureCounter : IDisposable
    {
        private readonly Action<ContactAllocationPhase, bool>? _prior;

        internal int Count;

        internal SupportCaptureCounter() => _prior = ContactAllocationDiagnostics.Exchange(Observe);

        private void Observe(ContactAllocationPhase phase, bool begin)
        {
            if (begin && phase == ContactAllocationPhase.RepresentedSupportCapture)
                Count++;
        }

        public void Dispose() => ContactAllocationDiagnostics.SetObserver(_prior);
    }

    [Theory]
    [InlineData("tile")]
    [InlineData("active-dynamics")]
    public void WarmCostRecipeDependentQueriesDoNotAllocate(string scenario)
    {
        var recipe = PhysicsCostRecipe.Read(CostFixtures.PathFor("physics-ticks.json"));
        Assert.Contains(scenario, recipe.Cases);
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { WorkerMode = JoltWorkerMode.Pool });
        var scene = new PhysicsCostScene(recipe, tile: scenario == "tile");
        scene.Install(world);
        var meter = new JoltCostQueryMeter(world);

        var warm = Step(0);
        meter.Reset();
        Assert.Equal(recipe.ManagedAgents, scene.AdvanceAgents(meter, warm.Heading));

        var sample = Step(1);
        meter.Reset();
        int hits;
        // The no-GC budget must also hold the allocating baseline.
        using (AllocationRegion.Start(nameof(WarmCostRecipeDependentQueriesDoNotAllocate), 64 * 1024 * 1024))
            hits = scene.AdvanceAgents(meter, sample.Heading);

        Assert.Equal(recipe.ManagedAgents, hits);
        Assert.All(scene.Agents, agent => Assert.True(agent.Position.X > 2));
        Assert.Equal(new JoltCostQueryMeter.QueryCounts(16, 16, 16, 8), meter.Counts);
        Assert.True(meter.CompleteFootprints);
        Assert.Equal(0, meter.AllocatedBytes);

        PhysicsCostTickInput Step(int tick)
        {
            var input = PhysicsCostTickInput.At(tick);
            scene.ApplyCommands(world, input);
            world.Step(scene.TickSeconds);
            return input;
        }
    }
}
