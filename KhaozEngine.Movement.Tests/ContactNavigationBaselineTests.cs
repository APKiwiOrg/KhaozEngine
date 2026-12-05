using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;
using KhaozEngine.Tests.Physics;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Movement.Fixtures.ContactNavigationFixture;

namespace KhaozEngine.Tests.Movement;

public class ContactNavigationBaselineTests(ITestOutputHelper output)
{
    public static TheoryData<string, string> Baselines => new()
    {
        { "low-lip-bank", "85705e68a74cebb3f79657d31a006f23e24082df5a44da0119e20fadbd955bf8" },
        { "deck-over-ground", "93c3745173a787cc41e07a2da6fe657142d04d9ec372691de2f0a219867c3847" },
        { "wade-only-pool", "e593c98262743500e706b12c269a0d3022449dfab97788e18f6324e42fa660bc" },
        { "rebased-origin", "fe27b7c5c742ec389fe72aa63a80fd15ea9a0d5581c6662fc5523e5912403628" },
        { "mixed-legacy-contact", "84257d0112144d603ba5c68585572f8e5c40fc659b7d82be081d155af8aadd54" },
        { "stair-accepted-refused", "d99a44b73e4aa48e2ac9e0d3cdb7a5a0902f3ccd493d947e29bfed24424df821" },
        { "multi-layer-row-bands", "d85b4cfe97c054cc7861df903986a3132d17293087bd91da0577b6d22e42a7d8" },
    };

    public static IEnumerable<object[]> BackendBaselines =>
        PhysicsBackendWorlds.WithBackends(Baselines.Select(row => row.ToArray()));

    [Theory, Trait("Category", "PhysicsParity")]
    [MemberData(nameof(BackendBaselines))]
    public void SerialBakeMatchesNormalizedFullFileBaseline(string fixture, string sha256, bool candidate)
    {
        BaselineBake first = BuildFixture(fixture, candidate: candidate);
        BaselineBake second = BuildFixture(fixture, candidate ? new NavBakeExecution(3) : null, candidate);
        Assert.Equal(first.Bake.ProfileNames, second.Bake.ProfileNames);
        foreach (string name in first.Bake.ProfileNames)
            SameGraphBits(first.Bake.GetProfile(name), second.Bake.GetProfile(name));
        byte[] firstFile = NormalizeFile(first), secondFile = NormalizeFile(second);
        Assert.Equal(firstFile, secondFile);
        AssertFixture(fixture, first);
        string actualHash = Convert.ToHexStringLower(SHA256.HashData(firstFile));
        output.WriteLine($"{fixture} {(candidate ? PhysicsBackend.Jolt : PhysicsBackend.Bepu)}: {actualHash}");
        if (!candidate) Assert.Equal(sha256, actualHash);
        else
        {
            byte[] serialized = ContactBakeFile.Write(first.Bake);
            GroundNavigationBake loaded = ContactBakeFile.Load(serialized, first.Expectation);
            Assert.Equal(serialized, ContactBakeFile.Write(loaded));
            foreach (string name in first.Bake.ProfileNames)
                SameGraphBits(first.Bake.GetProfile(name), loaded.GetProfile(name));
            AssertFixture(fixture, new(loaded, first.Expectation));
        }
    }

    internal sealed record BaselineBake(GroundNavigationBake Bake, NavBakeExpectation Expectation);

    internal static BaselineBake BuildFixture(string fixture, NavBakeExecution? execution = null,
        bool candidate = PhysicsBackendWorlds.DefaultIsCandidate) => fixture switch
    {
        "low-lip-bank" => LowLipBank(execution, candidate),
        "deck-over-ground" => DeckOverGround(execution, candidate),
        "wade-only-pool" => WadeOnlyPool(execution, candidate),
        "rebased-origin" => RebasedOrigin(execution, candidate),
        "mixed-legacy-contact" => MixedLegacyContact(execution, candidate),
        "stair-accepted-refused" => Stair(extended: true, execution, candidate),
        "multi-layer-row-bands" => Stair(extended: false, execution, candidate),
        _ => throw new ArgumentOutOfRangeException(nameof(fixture)),
    };

    internal static byte[] NormalizeFile(BaselineBake fixture)
    {
        byte[] file = GroundNavigationBakeRoundTripTests.Write(fixture.Bake);
        int length = (int)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(8));
        Assert.Equal(NavBakeIdentity.Encode(fixture.Expectation, NavBakeIdentity.CurrentEngineVersion),
            file.AsSpan(52, length).ToArray());
        // Only the engine identity varies between releases. Keep the header and entire payload pinned.
        byte[] identity = NavBakeIdentity.Encode(fixture.Expectation, "0.0.0-golden");
        byte[] normalized = [.. file.AsSpan(0, 52), .. identity, .. file.AsSpan(52 + length)];
        BinaryPrimitives.WriteUInt32LittleEndian(normalized.AsSpan(8), (uint)identity.Length);
        return normalized;
    }

    static BaselineBake Bake(GroundMoveContext context, PhysicsNavBakeOptions options, NavBakeExecution? execution,
        params NavBakeProfile[] profiles)
    {
        var expected = new NavBakeExpectation(options, ContactBakeFile.Sources(), profiles);
        using var capture = PhysicsNavBake.Capture(context, options, _ => 0);
        return new(GroundNavigationBake.Create(capture, expected.Sources, profiles, execution), expected);
    }

    static BaselineBake LowLipBank(NavBakeExecution? execution, bool candidate)
    {
        using var world = LowLipTraversalTests.LipWorld(PhysicsBackendWorlds.Create(candidate));
        using var context = Context(world);
        return Bake(context, Options, execution, new NavBakeProfile("player", Tuning with { CapsuleRadius = 0.3f }, default));
    }

    static BaselineBake DeckOverGround(NavBakeExecution? execution, bool candidate)
    {
        using var scene = new OrdinaryContactScene(Tuning, candidate: candidate, install: (world, builder) =>
        {
            Box(world, builder, "floor", new(-8, -0.2f, -8), new(8, 0, 8));
            Box(world, builder, "deck", new(-2, 2, -2), new(2, 2.1f, 2));
        });
        using var context = Context(scene);
        return Bake(context, Options, execution, new NavBakeProfile("player", Tuning, default));
    }

    static BaselineBake WadeOnlyPool(NavBakeExecution? execution, bool candidate)
    {
        using var world = SwimTraversalProbeTests.PoolWorld(PhysicsBackendWorlds.Create(candidate));
        using var context = Context(world, ContactNavigationWaterTests.PoolHeight, MovementWaterField.Level("world", 0, -4));
        return Bake(context, ContactNavigationWaterTests.PoolOptions, execution,
            new NavBakeProfile("player", Tuning with { Water = new(WaterTraversalMode.WadeOnly) }, default));
    }

    static BaselineBake RebasedOrigin(NavBakeExecution? execution, bool candidate)
    {
        MoveTuning tuning = Tuning with { CapsuleRadius = 0.3f };
        using var scene = new OrdinaryContactScene(tuning, origin: new(8, 2, -4), candidate: candidate, install: (world, builder) =>
        {
            Box(world, builder, "floor", new(-8, -0.25f, -8), new(8, 0, 8));
            Box(world, builder, "lip", new(0, 0, -2), new(2, 0.03125f, 2));
        });
        using var context = Context(scene);
        return Bake(context, Options with { MinX = -1.5f, MaxX = 1.5f }, execution, new NavBakeProfile("player", tuning, default));
    }

    static BaselineBake MixedLegacyContact(NavBakeExecution? execution, bool candidate)
    {
        using var world = GroundTraversalProbeTests.FlatWorld(PhysicsBackendWorlds.Create(candidate));
        var water = MovementWaterField.Level("world", 0.1f, -4);
        using var context = Context(world, water: water, medium: (_, _, _) => new MovementMedium(0.1f, true, 1));
        return Bake(context, Options with { SampleWater = true }, execution,
            new("a-legacy", Tuning with { Controller = MovementControllerKind.Legacy, Water = default }, default) { Aquatic = true },
            new("z-contact", Tuning with { Water = new(WaterTraversalMode.WadeOnly) }, default));
    }

    static BaselineBake Stair(bool extended, NavBakeExecution? execution, bool candidate)
    {
        MoveTuning tuning = Tuning with
        { CapsuleRadius = 0.04f, CapsuleHalfHeight = 0.15625f, StepHeight = 0.21f, MaxStepClimbSpeed = 0 };
        using var scene = new OrdinaryContactScene(tuning, origin: extended ? Vector3.Zero : new(8, 2, -4),
            candidate: candidate,
            install: (world, builder) =>
            {
                Box(world, builder, "floor", new(-8, -0.2f, -8), new(8, 0, 8));
                Box(world, builder, "left", new(-4, 0, -2), new(0, 0.1875f, 2));
                Box(world, builder, "right", new(0, 0.34375f, -2), new(4, 0.375f, 2));
                if (extended)
                    Box(world, builder, "wall", new(-0.02f, 0.1875f, 0.5f), new(0.02f, 1, 1.5f));
            });
        using var context = Context(scene);
        var options = extended
            ? Options with { MinX = -1, MaxX = 1, MinZ = -1.5f, MaxZ = 1.5f, CellSize = 1 }
            : Options with { MinX = -0.3f, MaxX = 0.3f, MinZ = -1.5f, MaxZ = 1.5f, CellSize = 0.3f };
        return Bake(context, options, execution, new NavBakeProfile("player", tuning, default));
    }

    internal static void AssertFixture(string fixture, BaselineBake result)
    {
        GroundNavigation nav = result.Bake.GetProfile(fixture == "mixed-legacy-contact" ? "z-contact" : "player");
        switch (fixture)
        {
            case "low-lip-bank":
                Assert.Equal(0.025f, Resting(nav, new(-0.075f, 0, 0.125f)));
                break;
            case "deck-over-ground":
                Assert.Equal(2, nav.Space.Layers.Count);
                Assert.Equal(0f, Resting(nav, new(-0.075f, 0, 0.125f)));
                Assert.Equal(2.1f, Resting(nav, new(-0.075f, 2.1f, 0.125f)));
                break;
            case "wade-only-pool":
                Assert.Null(Resting(nav, new(0.25f, -2, 0.25f)));
                Assert.Equal(0f, Resting(nav, new(-2.25f, 0, 0.25f)));
                break;
            case "rebased-origin":
                Assert.Equal(0.03125f, Resting(nav, new(-0.125f, 0, 0.125f)));
                break;
            case "mixed-legacy-contact":
                Assert.All(result.Bake.GetProfile("a-legacy").Space.Layers, grid => Assert.False(grid.HasRestingHeights));
                Assert.All(nav.Space.Layers, grid => Assert.True(grid.HasRestingHeights));
                break;
            case "stair-accepted-refused":
                Assert.NotEmpty(nav.Graph.Links);
                Assert.Contains(nav.Space.Links, link => !nav.Graph.Links.Contains(link) &&
                    nav.Graph.IsNodePassable(link.FromLayer, link.FromX, link.FromZ) &&
                    nav.Graph.IsNodePassable(link.ToLayer, link.ToX, link.ToZ));
                break;
            case "multi-layer-row-bands":
                Assert.True(nav.Space.Layers.Count > 1);
                Assert.Equal(0.3f, nav.Space.Layers[0].CellSize);
                Assert.True(nav.Space.Layers[0].Height >= 9);
                for (int row = 1; row < nav.Space.Layers[0].Height; row++)
                {
                    Assert.Contains(nav.Graph.Links, link => link.FromZ == row - 1 && link.ToZ == row);
                    Assert.Contains(nav.Graph.Layers, layer => Enumerable.Range(0, layer.Width)
                        .Any(x => (layer.ExitMask(x, row - 1) & (1 << 2)) != 0));
                }
                break;
        }
    }
}
