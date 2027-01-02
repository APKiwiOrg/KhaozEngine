using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Movement.Fixtures;
using KhaozEngine.Tests.Physics;
using Xunit;
using static KhaozEngine.Tests.Movement.Fixtures.ContactNavigationFixture;

namespace KhaozEngine.Tests.Movement;

public sealed class ContactNavigationProofReuseBaselineTests
{
    const string RowBands = "multi-layer-row-bands";

    static IEnumerable<string> Fixtures => ContactNavigationBaselineTests.Baselines.Select(row => (string)row[0]);

    public static IEnumerable<object[]> Workers => Fixtures.SelectMany(fixture =>
        Degrees(fixture).Except(fixture == RowBands ? [1, 3] : [1]).Select(degree => new object[] { fixture, degree }));

    // A replay runs on the caller without any reuse, so the degree cannot reach it. One scene repeats it after workers.
    public static IEnumerable<object[]> Orders => Fixtures.Select(fixture => new object[] { fixture, 1 }).Append([RowBands, 3]);

    // A degree that splits every phase into the same bands as a lower one repeats that bake. Degree 1 has no bands.
    internal static IEnumerable<int> Degrees(string fixture)
    {
        var (captured, layers, links) = Phases(fixture);
        return new[] { 1, 2, 3, 8, layers + 1 }.DistinctBy(degree =>
            degree == 1 ? default : (Bands(degree, captured), Bands(degree, layers), Bands(degree, links)));
        int Bands(int degree, int rows) => ContactNavigationWorkers.BandCount(Math.Min(degree, captured), rows);
    }

    // The captured rows, layer rows and link candidates that admission, edges and links split.
    internal static (int Captured, int Layers, int Links) Phases(string fixture) => fixture switch
    {
        "deck-over-ground" => (8, 16, 0),
        "wade-only-pool" => (12, 12, 0),
        "stair-accepted-refused" => (3, 6, 14),
        RowBands => (10, 20, 56),
        "wide-lip-576" => (48, 48, 0),
        "single-flat" => (1, 1, 0),
        _ => (8, 8, 0),
    };

    [Theory, Trait("Category", "NativePhysics")]
    [MemberData(nameof(Workers))]
    public void WorkersDoNotChangeThePinnedBytes(string fixture, int degree) => InPinnedScene(fixture, (context, options, profiles) =>
    {
        using var hooks = ContactNavigationBuildHooks.Install(ContactNavigationReuseFixture.Hooks(ContactNavigationReuseMode.Off));
        using var capture = PhysicsNavBake.Capture(context, options, _ => 0);
        Pinned(fixture, capture, options, profiles, new(degree));
    });

    [Theory, Trait("Category", "NativePhysics")]
    [MemberData(nameof(Orders))]
    public void SourceAndDirectionOrderDoNotChangeBakeBytes(string fixture, int degree) => InPinnedScene(fixture, (context, options, profiles) =>
    {
        using var hooks = ContactNavigationBuildHooks.Install(ContactNavigationReuseFixture.Hooks(ContactNavigationReuseMode.Off));
        var execution = new NavBakeExecution(degree);
        using var capture = PhysicsNavBake.Capture(context, options, _ => 0);
        GroundNavigationBake bake = Pinned(fixture, capture, options, profiles, execution);
        byte[] canonical = GroundNavigationBakeRoundTripTests.Write(bake);
        foreach (var order in new[] { (true, false), (false, true), (true, true) })
        {
            ContactNavigationReuseFixture.ProveInOrder(capture, context, bake, order.Item1, order.Item2,
                ContactNavigationReusePolicy.Capture(execution));
            Assert.Equal(canonical, GroundNavigationBakeRoundTripTests.Write(bake));
            ContactNavigationReuseFixture.Released();
        }
    });

    static GroundNavigationBake Pinned(string fixture, PhysicsNavBake capture, PhysicsNavBakeOptions options,
        NavBakeProfile[] profiles, NavBakeExecution execution)
    {
        var expected = new NavBakeExpectation(options, ContactBakeFile.Sources(), profiles);
        var bake = GroundNavigationBake.Create(capture, expected.Sources, profiles, execution);
        ContactNavigationBaselineTests.AssertFixture(fixture, new(bake, expected));
        Assert.Equal(JoltNavigationBakePins.Contact[fixture],
            Convert.ToHexStringLower(SHA256.HashData(ContactNavigationBaselineTests.NormalizeFile(new(bake, expected)))));
        return bake;
    }

    // Independent reconstruction retains every original operand. Its first file must still match the original pin.
    static void InPinnedScene(string fixture, Action<GroundMoveContext, PhysicsNavBakeOptions, NavBakeProfile[]> run)
    {
        if (fixture is "low-lip-bank" or "wade-only-pool" or "mixed-legacy-contact")
        {
            IPhysicsWorld backend = PhysicsBackendWorlds.CreateDefault();
            using var world = fixture == "low-lip-bank" ? LowLipTraversalTests.LipWorld(backend) :
                fixture == "wade-only-pool" ? SwimTraversalProbeTests.PoolWorld(backend) : GroundTraversalProbeTests.FlatWorld(backend);
            IMovementWaterField? water = fixture == "wade-only-pool" ? MovementWaterField.Level("world", 0, -4) :
                fixture == "mixed-legacy-contact" ? MovementWaterField.Level("world", 0.1f, -4) : null;
            using var context = Context(world, fixture == "wade-only-pool" ? ContactNavigationWaterTests.PoolHeight : null,
                water, fixture == "mixed-legacy-contact" ? (_, _, _) => new MovementMedium(0.1f, true, 1) : null);
            NavBakeProfile[] profiles = fixture switch
            {
                "low-lip-bank" => [new("player", Tuning with { CapsuleRadius = 0.3f }, default)],
                "wade-only-pool" => [new("player", Tuning with { Water = new(WaterTraversalMode.WadeOnly) }, default)],
                _ => [new("a-legacy", Tuning with { Controller = MovementControllerKind.Legacy, Water = default }, default) { Aquatic = true },
                    new("z-contact", Tuning with { Water = new(WaterTraversalMode.WadeOnly) }, default)],
            };
            run(context, fixture == "wade-only-pool" ? ContactNavigationWaterTests.PoolOptions :
                Options with { SampleWater = fixture == "mixed-legacy-contact" }, profiles);
            return;
        }
        bool stairs = fixture is "stair-accepted-refused" or "multi-layer-row-bands";
        bool extended = fixture == "stair-accepted-refused";
        MoveTuning tuning = stairs ? Tuning with
        { CapsuleRadius = 0.04f, CapsuleHalfHeight = 0.15625f, StepHeight = 0.21f, MaxStepClimbSpeed = 0 } :
            fixture == "rebased-origin" ? Tuning with { CapsuleRadius = 0.3f } : Tuning;
        using var scene = new OrdinaryContactScene(tuning,
            origin: fixture == "rebased-origin" || stairs && !extended ? new(8, 2, -4) : Vector3.Zero,
            install: (world, builder) =>
            {
                Box(world, builder, "floor", new(-8, fixture == "rebased-origin" ? -0.25f : -0.2f, -8), new(8, 0, 8));
                if (stairs)
                {
                    Box(world, builder, "left", new(-4, 0, -2), new(0, 0.1875f, 2));
                    Box(world, builder, "right", new(0, 0.34375f, -2), new(4, 0.375f, 2));
                    if (extended) Box(world, builder, "wall", new(-0.02f, 0.1875f, 0.5f), new(0.02f, 1, 1.5f));
                }
                else if (fixture == "rebased-origin") Box(world, builder, "lip", new(0, 0, -2), new(2, 0.03125f, 2));
                else Box(world, builder, "deck", new(-2, 2, -2), new(2, 2.1f, 2));
            });
        using var sceneContext = Context(scene);
        var options = fixture switch
        {
            "rebased-origin" => Options with { MinX = -1.5f, MaxX = 1.5f },
            "stair-accepted-refused" => Options with { MinX = -1, MaxX = 1, MinZ = -1.5f, MaxZ = 1.5f, CellSize = 1 },
            "multi-layer-row-bands" => Options with { MinX = -0.3f, MaxX = 0.3f, MinZ = -1.5f, MaxZ = 1.5f, CellSize = 0.3f },
            _ => Options,
        };
        run(sceneContext, options, [new("player", tuning, default)]);
    }
}
