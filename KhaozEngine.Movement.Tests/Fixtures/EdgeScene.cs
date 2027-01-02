using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;

namespace KhaozEngine.Tests.Movement.Fixtures;

/// <summary>What a body can stand near on the ledge of an <see cref="EdgeScene"/>.</summary>
public enum LedgeShape { Straight, OuterCorner, InnerCorner, BesideAWall, Narrow }

/// <summary>A ledge over a floor with its edge at X zero, and the same bake cut beside the edge into the blocks of a path
/// world.</summary>
internal sealed class EdgeScene : IDisposable
{
    internal const float Top = 2.5f;

    /// <summary>Where the wall beside the ledge begins. Its columns begin a little nearer to the body.</summary>
    internal const float Wall = 0.33f;

    private readonly OrdinaryContactScene _scene;
    private readonly PhysicsNavBake _capture;
    private readonly float _high;
    private PathWorldLoader? _pieces;

    /// <param name="shape">What lies beside the edge.</param>
    /// <param name="legacy">Whether the legacy controller moves the bodies.</param>
    /// <param name="drops">Whether the map has ways down.</param>
    /// <param name="cell">The size of a column.</param>
    /// <param name="within">How much of a column lies before the edge at X zero, from zero to one.</param>
    /// <param name="aside">The same for the edge at Z zero.</param>
    /// <param name="high">How high the ledge lies over the floor.</param>
    /// <param name="radius">The radius of the body, zero for the one of the other scenes.</param>
    /// <param name="fenced">Whether a fence over Z 0 to 0.25 parts the ledge, and the floor from X 0.75 on.</param>
    /// <param name="bridged">Whether a deck as high as the ledge lies over the floor from X 0.75 and Z 0 on. It joins the
    /// ledge of an inner corner.</param>
    internal EdgeScene(LedgeShape shape, bool legacy = false, bool drops = false, float cell = 0.25f, float within = 0f,
        float aside = 0f, bool fenced = false, float high = Top, float radius = 0f, bool bridged = false)
    {
        _high = high;
        Tuning = legacy
            ? ContactDropFixture.Tuning with { Controller = MovementControllerKind.Legacy, Water = default }
            : ContactDropFixture.Tuning;
        if (radius > 0f) Tuning = Tuning with { CapsuleRadius = radius };
        (Vector2 Min, Vector2 Max)[] ledges = shape switch
        {
            LedgeShape.OuterCorner => [(new(-8, -8), new(0, 0))],
            LedgeShape.InnerCorner => [(new(-8, -8), new(0, 8)), (new(0, -8), new(8, 0))],
            LedgeShape.Narrow => [(new(-0.3f, -8), new(0, 8))],
            _ => [(new(-8, -8), new(0, 8))],
        };
        _scene = new(ContactDropFixture.Tuning with { CapsuleRadius = Tuning.CapsuleRadius }, (x, z) => Array.Exists(ledges, at => Holds(at, x, z)) ? high : 0f,
            extent: new(new(-20, -10, -20), new(20, 12, 20), 0, 10), install: (world, builder) =>
            {
                ContactNavigationFixture.Box(world, builder, "floor", new(-8, -1, -8), new(8, 0, 8));
                for (int i = 0; i < ledges.Length; i++)
                    ContactNavigationFixture.Box(world, builder, $"ledge-{i}", new(ledges[i].Min.X, 0, ledges[i].Min.Y),
                        new(ledges[i].Max.X, high, ledges[i].Max.Y));
                if (shape == LedgeShape.BesideAWall)
                    ContactNavigationFixture.Box(world, builder, "wall", new(-8, 0, Wall), new(8, 6, 8));
                if (bridged)
                    ContactNavigationFixture.Box(world, builder, "deck", new(0.75f, high - 0.2f, 0), new(8, high, 8));
                if (!fenced) return;
                ContactNavigationFixture.Box(world, builder, "fence-above", new(-8, high, 0), new(0, 6, 0.25f));
                ContactNavigationFixture.Box(world, builder, "fence-below", new(0.75f, 0, 0), new(8, 6, 0.25f));
            });
        Context = ContactNavigationFixture.Context(_scene);
        float half = cell * MathF.Max(3f, MathF.Round(1.5f / cell));
        float x = -half - within * cell, z = -half - aside * cell;
        _capture = PhysicsNavBake.Capture(Context, new(x, z, x + 2f * half, z + 2f * half, cell, 9, 12,
            Tuning.MaxSlopeRadians, 256, 512), _ => 0);
        Whole = _capture.BuildProfile(Tuning, default, new GroundProfileOptions { MaxDropMetres = drops ? 4 : 0 });
    }

    internal MoveTuning Tuning { get; }

    internal GroundMoveContext Context { get; }

    internal GroundNavigation Whole { get; }

    /// <summary>The same bake in blocks, with a border between the edge and the first stands on the ledge.</summary>
    internal PathWorldLoader Pieces => _pieces ??= Cut();

    internal Vector3 Feet(in MoveState body) => body.Position - Vector3.UnitY * Tuning.CapsuleHalfHeight;

    /// <summary>A body that the live controller holds on the ledge near this place, or nothing where it falls.</summary>
    internal MoveState? Settled(float x, float z)
    {
        var body = new MoveState { Position = new(x, _high + Tuning.CapsuleHalfHeight, z), Grounded = true, SpeedScale = 1f };
        for (int tick = 0; tick < 40; tick++)
        {
            MoveState next = NpcGroundMovement.Hold(body, PiecesWalk.Dt, Tuning, Context);
            if (!next.Grounded || Feet(next).Y < _high - Tuning.StepHeight) return null;
            if (next.Position == body.Position) return next;
            body = next;
        }
        return body;
    }

    internal PiecesWalk Walk(GroundNavigation map, in MoveState body, Vector3 goal, RouteApproachOptions? options = null,
        PathFollowConfig? follow = null)
        => new(new MoveToRange(map, follow, options ?? RouteApproachOptions.Default), body, Tuning,
            ReachTarget.Point(goal + Vector3.UnitY * Tuning.CapsuleHalfHeight), 0.01f, run: false, Context);

    private PathWorldLoader Cut()
    {
        PhysicsNavBakeOptions options = Whole.Footprint.Options;
        float before = (64 - 5) * options.CellSize;
        return new PathWorldLoader(Whole, new(64 - 5, 64 - 5, options.MinX - before, options.MinZ - before)).LoadAll();
    }

    private static bool Holds((Vector2 Min, Vector2 Max) box, float x, float z)
        => x >= box.Min.X && x < box.Max.X && z >= box.Min.Y && z < box.Max.Y;

    public void Dispose()
    {
        _pieces?.Dispose();
        _capture.Dispose();
        Context.Dispose();
        _scene.Dispose();
    }
}
