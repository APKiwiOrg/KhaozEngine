using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Physics;

namespace KhaozEngine.Tests.Movement.Fixtures;

/// <summary>A slope of four metres between two levels of ground, whose bake is cut into the blocks of a path world. The
/// drop leads from column 2 to column 9.</summary>
internal sealed class PiecesSlope : IDisposable
{
    private readonly ContactTerrainFixture _scene;

    /// <param name="cut">The column of the map where a new block begins, zero for one block.</param>
    /// <param name="acrossSquares">Whether the blocks on both sides lie in two files.</param>
    /// <param name="oldBlockBytes">How much the holds may keep.</param>
    /// <param name="extra">What else stands in the scene.</param>
    /// <param name="minX">Where the map begins on the upper level.</param>
    internal PiecesSlope(int cut, bool acrossSquares = false, ulong oldBlockBytes = 1 << 20,
        Action<IPhysicsWorld, OrdinaryMovementRegistration.Builder>? extra = null, float minX = -1f)
    {
        _scene = new(4, terrainEvidence: true, extra: extra, minX: minX);
        Whole = Bake(_scene);
        PhysicsNavBakeOptions options = _scene.Capture.Options;
        int x = (acrossSquares ? 256 : 64) - cut;
        Pieces = new(Whole, new(x, 0, options.MinX - x * options.CellSize, options.MinZ), oldBlockBytes);
        Pieces.LoadAll();
        Source = Pieces.BlockAt(Above);
        Landing = Pieces.BlockAt(Below);
    }

    internal static MoveTuning Tuning => ContactTerrainFixture.Tuning;
    internal static Vector3 Above => new(-0.375f, 4f, 0.125f);
    internal static Vector3 Below => new(1.375f, 0f, 0.125f);

    internal GroundNavigation Whole { get; }
    internal PathWorldLoader Pieces { get; }
    internal GroundMoveContext Context => _scene.Context;
    internal NavBlockPlace Source { get; }
    internal NavBlockPlace Landing { get; }

    internal static GroundNavigation Bake(ContactTerrainFixture scene) => scene.Capture.BuildProfile(Tuning, default,
        new GroundProfileOptions { MaxDropMetres = 6, AllowTerrainDescents = true });

    /// <summary>A walk down to the lower end, from the upper one unless another place is given.</summary>
    internal PiecesWalk Walk(GroundNavigation map, bool run = false, Vector3? from = null, GroundMoveContext? context = null)
        => Walk(map, context ?? Context, from ?? Above, Below, run);

    /// <summary>A walk from one place to another on any scene.</summary>
    internal static PiecesWalk Walk(GroundNavigation map, GroundMoveContext context, Vector3 from, Vector3 to, bool run = false)
        => new(new MoveToRange(map, null, RouteApproachOptions.Default), Standing(from), Tuning,
            ReachTarget.Point(to + Vector3.UnitY * Tuning.CapsuleHalfHeight), 0.01f, run, context);

    /// <summary>The link between the two ends.</summary>
    internal NavLink Link => Whole.Graph.Links.Single(link => link.Kind == NavLinkKind.Drop &&
        ContactDropProof.Feet(Whole.Graph.Space.Layers[link.FromLayer], link.FromX, link.FromZ) == Above &&
        ContactDropProof.Feet(Whole.Graph.Space.Layers[link.ToLayer], link.ToX, link.ToZ) == Below);

    internal static MoveState Standing(Vector3 feet)
        => new() { Position = feet + Vector3.UnitY * Tuning.CapsuleHalfHeight, Grounded = true, SpeedScale = 1f };

    public void Dispose()
    {
        Pieces.Dispose();
        _scene.Dispose();
    }
}
