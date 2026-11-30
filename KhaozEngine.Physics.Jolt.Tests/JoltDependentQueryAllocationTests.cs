using JoltSpike.Cost;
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
