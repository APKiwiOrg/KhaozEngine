using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Native.Interop;
using KhaozEngine.Navigation;
using KhaozEngine.Physics;

namespace KhaozEngine.Tests.Movement.Fixtures;

/// <summary>A ledge four metres over a floor, whose bake is cut into the blocks of a path world. The edge lies between
/// columns 2 and 3, and the drop leads from the one to the other.</summary>
internal sealed class PiecesDrop : IDisposable
{
    internal const float Roof = 7.5f;

    private readonly ContactDropFixture _scene;

    internal static MoveTuning Tuning => ContactDropFixture.Tuning;

    /// <param name="cut">The column of the map where a new block begins, zero for one block.</param>
    /// <param name="acrossSquares">Whether the blocks on both sides lie in two files.</param>
    /// <param name="oldBlockBytes">How much the holds may keep.</param>
    /// <param name="roofed">Whether another floor lies over both, at the height of <see cref="Roof"/>.</param>
    /// <param name="water">The water around both, or none.</param>
    internal PiecesDrop(int cut, bool acrossSquares = false, ulong oldBlockBytes = 1 << 20, bool roofed = false,
        IMovementWaterField? water = null)
    {
        _scene = new(water: water, install: (world, builder) =>
        {
            if (roofed) ContactNavigationFixture.Box(world, builder, "roof", new(-8, Roof - 0.5f, -8), new(8, Roof, 8));
        });
        Whole = _scene.Capture.BuildProfile(Tuning, default, new GroundProfileOptions { MaxDropMetres = 6 });
        PhysicsNavBakeOptions options = ContactDropFixture.Options;
        int x = (acrossSquares ? 256 : 64) - cut;
        Pieces = new(Whole, new(x, 0, options.MinX - x * options.CellSize, options.MinZ), oldBlockBytes);
        Pieces.LoadAll();
        Source = Pieces.BlockAt(Above);
        Landing = Pieces.BlockAt(Below);
    }

    internal static Vector3 Above => new(-0.25f, 4f, 0f);

    internal static Vector3 Below => new(0.25f, 0f, 0f);

    internal GroundNavigation Whole { get; }

    internal PathWorldLoader Pieces { get; }

    internal GroundMoveContext Context => _scene.Context;

    /// <summary>The blocks of both ends, which can be one.</summary>
    internal NavBlockPlace Source { get; }

    internal NavBlockPlace Landing { get; }

    /// <summary>A walk from the far end of the ledge down to the far end of the floor.</summary>
    internal PiecesWalk Walk(GroundNavigation map, RouteApproachOptions? options = null, PathFollowConfig? follow = null)
        => From(new(-1.25f, 4f, 0f), map, options, follow);

    /// <summary>The same walk from another place.</summary>
    internal PiecesWalk From(Vector3 feet, GroundNavigation map, RouteApproachOptions? options = null,
        PathFollowConfig? follow = null)
        => new(new MoveToRange(map, follow, options ?? RouteApproachOptions.Default), Standing(feet), Tuning, Floor, 0.01f,
            run: false, Context);

    /// <summary>The same map, on which every way down counts as a slope.</summary>
    internal GroundNavigation WithSlopes()
    {
        PhysicsNavColumns ground = Whole.Footprint.Columns;
        var raw = new List<DescentRawBinding>();
        foreach (NavGrid grid in Whole.Graph.Space.Layers)
            for (int z = 0; z < ground.Height; z++)
                for (int x = 0; x < ground.Width; x++)
                    if (grid.SurfaceHeightAt(x, z) is float height)
                        raw.Add(new(x, z, 0, BitConverter.SingleToInt32Bits(height), 0));
        var coverage = new DescentCoverage[ground.Width * ground.Height];
        Array.Fill(coverage, DescentCoverage.Complete);
        var evidence = new PhysicsNavDescentEvidence(ground.Options, ground.Width, ground.Height, [],
            new int[coverage.Length + 1], [], coverage, [.. raw], []);
        var slopes = new GroundNavigation(Whole.Graph, Tuning, Whole.Footprint, aquatic: false, Whole.MaxDropMetres,
            allowTerrainDescents: true);
        slopes.AttachTerrain(evidence, Whole.Graph.Links.Where(link => link.Kind == NavLinkKind.Drop),
            MathF.Cos(Tuning.MaxSlopeRadians));
        return slopes;
    }

    /// <summary>Records for every way down of <see cref="WithSlopes"/>, over ground that no shape of the scene has.</summary>
    internal GroundNativeDescents MadeUpSlopes()
    {
        var records = new GroundNativeDescents(drifted: false);
        foreach (NavLink link in Whole.Graph.Links.Where(link => link.Kind == NavLinkKind.Drop))
            records.Add(link, new(Math.Min(link.FromX, link.ToX), Math.Max(link.FromX, link.ToX),
                    Math.Min(link.FromZ, link.ToZ), Math.Max(link.FromZ, link.ToZ)), (_, _) => true,
                [Ground(0, Above.Y, Upper), Ground(1, 2f, khaoz_nav_face_set.KHAOZ_NAV_FACE_STEEP), Ground(2, Below.Y, Lower)]);
        return records;

        static (DescentFace, khaoz_nav_face_set) Ground(int part, float height, khaoz_nav_face_set sets)
            => (new(new("made-up", 7, part), new("world", "made-up"), analytic: true, PhysicsEvidenceKind.Triangle,
                [new(part, height, -1), new(part, height, 1), new(part + 1, height, 0)], Pose.Identity, 0f, 0f),
                sets | khaoz_nav_face_set.KHAOZ_NAV_FACE_ON_WAY);
    }

    private const khaoz_nav_face_set Upper = khaoz_nav_face_set.KHAOZ_NAV_FACE_UPPER | khaoz_nav_face_set.KHAOZ_NAV_FACE_SOURCE;
    private const khaoz_nav_face_set Lower = khaoz_nav_face_set.KHAOZ_NAV_FACE_LANDING | khaoz_nav_face_set.KHAOZ_NAV_FACE_TARGET;

    internal static ReachTarget Floor => ReachTarget.Point(new(1.25f, Tuning.CapsuleHalfHeight, 0f));

    internal static ReachTarget Ledge => ReachTarget.Point(new(-1.25f, 4f + Tuning.CapsuleHalfHeight, 0f));

    internal static MoveState Standing(Vector3 feet)
        => new() { Position = feet + Vector3.UnitY * Tuning.CapsuleHalfHeight, Grounded = true, SpeedScale = 1f };

    /// <summary>Walks until the body is in the air, and says on which tick that was.</summary>
    internal static int IntoTheAir(PiecesWalk walk)
    {
        for (int tick = 0; tick < 120; tick++)
        {
            walk.Tick();
            if (!walk.Body.Grounded) return tick;
        }
        throw new InvalidOperationException("The body never left the ledge.");
    }

    /// <summary>Walks until the body stands again.</summary>
    internal static List<WalkTick> ToTheGround(PiecesWalk walk)
    {
        var fallen = new List<WalkTick>();
        while (!walk.Body.Grounded && fallen.Count < 120) fallen.Add(walk.Tick());
        return fallen;
    }

    public void Dispose()
    {
        Pieces.Dispose();
        _scene.Dispose();
    }
}
