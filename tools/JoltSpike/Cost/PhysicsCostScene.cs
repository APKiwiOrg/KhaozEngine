using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Physics;

namespace JoltSpike.Cost;

internal readonly record struct PhysicsCostTickInput(Vector3 Linear, Vector3 Angular, Vector2 Heading)
{
    internal static PhysicsCostTickInput At(int tick) => new(
        new(.32f * ((tick / 30 & 1) == 0 ? 1 : -1), -.8f, .18f), new(0, .6f, 0),
        (tick / 45 & 1) == 0 ? Vector2.UnitX : -Vector2.UnitX);
}

internal sealed class PhysicsCostScene
{
    internal static readonly MoveTuning Tuning = MoveTuning.Default with { Controller = MovementControllerKind.Contact };
    internal const int CommandStride = 4;
    internal const float ProbeRange = 4f;
    private readonly RayHit[] _groundHits;

    internal readonly record struct StaticInput(BoxShape Shape, Pose Pose, PhysicsMaterial Material);
    internal readonly record struct DynamicInput(BoxShape Shape, Pose Pose, DynamicBodyDescription Description,
        PhysicsMaterial Material);

    internal float TickSeconds { get; }
    internal MoveState[] Agents { get; }
    internal DynamicBodyHandle[] Bodies { get; }
    internal StaticInput[] Statics { get; }
    internal DynamicInput[] Dynamics { get; }

    internal PhysicsCostScene(in PhysicsCostRecipe recipe, bool tile)
    {
        TickSeconds = 1f / recipe.RateHz;
        Agents = new MoveState[recipe.ManagedAgents];
        _groundHits = new RayHit[Agents.Length];
        Bodies = new DynamicBodyHandle[tile ? 4 : recipe.ActiveDynamics];
        for (int i = 0; i < Agents.Length; i++)
            Agents[i] = new MoveState { Position = new(2, Tuning.CapsuleHalfHeight, 2 + i), Grounded = true };

        int width = recipe.TileCountPerAxis;
        Statics = new StaticInput[width * width + 1];
        float half = recipe.TileEdgeMetres / 2;
        var floor = new BoxShape(new(half, .5f, half));
        PhysicsMaterial material = PhysicsMaterial.Default;
        for (int z = 0; z < width; z++)
            for (int x = 0; x < width; x++)
                Statics[z * width + x] = new(floor, Pose.At(new(x * recipe.TileEdgeMetres + half, -.5f,
                    z * recipe.TileEdgeMetres + half)), material);
        Statics[^1] = new(new BoxShape(new(.2f, .13f, 5)), Pose.At(new(4.5f, .13f, 6)), material);
        Dynamics = new DynamicInput[Bodies.Length];
        var prop = new BoxShape(new(.35f));
        for (int i = 0; i < Dynamics.Length; i++)
        {
            var pose = Pose.At(new(16 + i % 8 * .85f, .5f + i / 32 * .73f, 16 + i / 8 % 4 * .85f));
            var description = new DynamicBodyDescription(2) { SleepThreshold = 0, LinearVelocity = new(.1f, 0, 0) };
            Dynamics[i] = new(prop, pose, description, material);
        }
    }

    internal void Install(IPhysicsWorld world)
    {
        foreach (var input in Statics)
            world.AddStatic(input.Shape, input.Pose, input.Material);
        for (int i = 0; i < Dynamics.Length; i++)
        {
            var input = Dynamics[i];
            Bodies[i] = world.AddDynamic(input.Shape, input.Pose, input.Description, input.Material);
        }
    }

    internal int ApplyCommands(IPhysicsWorld world, in PhysicsCostTickInput input)
    {
        int commands = 0;
        for (int index = 0; index < Bodies.Length; index += CommandStride)
        {
            world.SetDynamicVelocity(Bodies[index], input.Linear, input.Angular);
            commands++;
        }
        return commands;
    }

    internal int AdvanceAgents(IPhysicsWorld world, Vector2 heading)
    {
        int hits = 0;
        for (int agent = 0; agent < Agents.Length; agent++)
        {
            Agents[agent] = CharacterMovement.StepTowards(Agents[agent], heading, false, TickSeconds,
                Flat, Tuning, world: world);
            if (world.Raycast(Agents[agent].Position + Vector3.UnitY, -Vector3.UnitY, ProbeRange,
                out _groundHits[agent], QueryFilter.StaticsOnly))
                hits++;
        }
        return hits;
    }

    private static float Flat(float x, float z) => 0;
}
