using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.MapDoc.Foliage;
using KhaozEngine.Tests.MapDoc.Prefabs;
using KhaozEngine.Tests.MapDoc.Scene;

namespace KhaozEngine.Tests.MapDoc.Water;

/// <summary>One water window of the reference: a world, an area and the allowances it runs under.</summary>
internal sealed record WaterCase(NativeSceneFixture World, float MinX, float MinZ, float MaxX, float MaxZ) : IDisposable
{
    internal double Padding { get; init; }
    internal float CellMetres { get; init; } = 2;
    internal MapWaterCompileLimits? Compiling { get; init; }
    internal MapQueryLimits Reading { get; init; } = new();
    internal MapSceneLimits? Preparing { get; init; }
    /// <summary>The id of the water body that stands under a yaw.</summary>
    internal string? TurnedBody { get; init; }
    /// <summary>A patch whose stored payload is gone.</summary>
    internal MapPatchKey? Lost { get; init; }

    internal WaterAnswer Compile(bool reuseDependencies = true, MapSceneAdmission? admission = null)
    {
        WorldFrame frame = WorldFrame.Nearest(MinX, MinZ);
        Vector2 origin = new Vector2(frame.X, frame.Z) * WorldFrame.Grid;
        var scope = new MapSceneScope(new(frame, new Vector2(MinX, MinZ) - origin, new Vector2(MaxX, MaxZ) - origin, null, null, Enum.GetValues<MapSurfaceRole>(), null, Reading),
            new(MinX, -100, MinZ, MaxX, 100, MaxZ), MapSceneChannels.Water, Padding);
        using MapDocumentSource source = Lost is null ? MapDocumentSource.FromDocument(World.Document) : NativeSceneFixtures.OpenTiled(World);
        if (Lost is { } lost) SurfaceStorageFixtures.DeletePayload(World.StorageDirectories[0], lost);
        MapSceneSourceResult captured = MapSceneSource.Capture(source, World.Assets);
        MapScopedSceneResult acquired = (captured.Source ?? throw new InvalidOperationException("water reference capture refused: " + captured.Status)).Acquire(scope);
        if (acquired.Scene is null) return new(acquired.Status, acquired.Findings, acquired.Capacity, acquired.Witness, null);
        using IDisposable? preparing = (admission ?? (Preparing is { } limits ? new MapSceneAdmission(limits) : null))?.Enter();
        MapScopedWaterResult water = MapWaterScopedCompiler.Compile(acquired.Scene, CellMetres, Compiling, reuseDependencies);
        return new(water.Status, water.Findings, water.Capacity, water.RequestedWitness, water);
    }

    public void Dispose() => World.Dispose();
}

/// <summary>What a window answers. A window that its scene already refuses has no compiled water.</summary>
internal sealed record WaterAnswer(MapSceneStatus Status, IReadOnlyList<string> Findings, MapSceneCapacity? Capacity, MapSceneWitness Requested,
    MapScopedWaterResult? Water) : IDisposable
{
    public void Dispose() => Water?.Dispose();
}

/// <summary>The boundary cases of the water reference, in file order.</summary>
internal static class MapWaterReferenceCases
{
    static readonly MapLatticeFrame Metre = FoliageFixtures.PositiveZMetre;
    static readonly MapLatticeFrame Third = Metre with { CellUnitMetres = new(1, 3) };

    internal static readonly OrderedDictionary<string, Func<WaterCase>> All = new(StringComparer.Ordinal)
    {
        ["one-patch"] = () => new(NativeSceneFixtures.Create("water-notch"), 0, 0, 1.25f, 2),
        ["patch-border"] = () => new(Coast(Metre, 60, 68, 2), 63, 0.25f, 65, 0.75f),
        ["cell-over-a-patch-border"] = () => new(Coast(Third, 60, 72, 6), 20.5f, 0.25f, 21, 0.75f),
        ["storage-tile-border"] = () => new(TileBorder(), 18.75f, 0, 19.25f, 1),
        ["negative-coordinates"] = () => new(World(WaterFixtures.SeaAcrossTheOrigin()), -1, -1, 1, 1),
        ["far-from-origin"] = () => new(FarCoast(), -31999.5f, 31998.25f, -31997.5f, 31998.75f),

        ["body-edge"] = () => new(DiagonalPond(), 1, 0.5f, 5.5f, 3),
        ["bodies-over-each-other"] = () => new(World(WaterFixtures.OceanOverCaves()), 5, -3, 7, -1),
        ["roof-contour-on-another-lattice"] = () => new(World(WaterFixtures.OceanOverCavesWithThirdMetreRoof()), 0.5f, -2, 3.5f, -1),

        ["room"] = () => new(World(PrefabFixtures.RoomWater()), 1, -3, 3, -1),
        ["room-above-its-exterior"] = () => new(World(PrefabFixtures.RoomWater(connected: true)), 1, -3, 3, -1),
        ["room-boundary"] = () => new(RoomBoundary(), 3, -3, 5, -1),
        ["portal"] = Portal,
        ["horizontal-opening"] = () => new(World(WaterFixtures.SinkholeCave(-5f)), 3, -3, 5, -1),
        ["turned-cave"] = () => new(World(PrefabFixtures.TangentWater()), 11, -7, 13, -5) { TurnedBody = "a/lake" },

        ["motion-padding"] = () => new(NativeSceneFixtures.Create("water-bent-one"), 0, 0, 2, 1) { Padding = 1 },

        ["incomplete-floor"] = () => new(NativeSceneFixtures.Create("water-missing"), 0, 0, 0.75f, 2),
        ["incomplete-padding"] = () => new(NativeSceneFixtures.Create("water-bent-missing-halo"), 0, 0, 1, 1) { Padding = 1 },
        ["invalid-portal-chain"] = () => new(World(WaterFixtures.SeaConnectedCaveWithInvalidPortalChain()), 7, -3, 9, -1),
        ["contour-not-representable"] = () => new(World(WaterFixtures.UnrepresentableContourCave()), 0, -0.03f, 0.03f, 0),
        ["unavailable-patch"] = () => new(ThreePatchCoast(), 42.05f, 0.25f, 42.25f, 0.75f) { Lost = new("coast-floor", 2, 0) },
        ["unavailable-patch-beside"] = () => new(ThreePatchCoast(), 40.25f, 0.25f, 41, 0.75f) { Lost = new("coast-floor", 2, 0) },
        ["roof-patch-lost-over-the-slot"] = () => new(RoofedCoast(), 1, 0.25f, 2, 0.75f) { Lost = new("hall-roof", 2, 0) },
        ["roof-patch-lost-behind-the-slot"] = () => new(RoofedCoast(), 1, 0.25f, 2, 0.75f) { Lost = new("hall-roof", 3, 0) },
        ["first-refusal-in-cell-order"] = () => new(ThreePatchCoast(hole: true), 40.25f, 0.25f, 42.25f, 0.75f) { Lost = new("coast-floor", 2, 0) },

        // The 64 m block around this cell needs more than these allowances, the cell does not.
        ["reads-met-by-the-cell"] = () => new(ThreePatchCoast(), 18.25f, 0.25f, 19, 0.75f) { Reading = new(MaxCandidatePatches: 2, MaxPageReads: 4, MaxRecordReads: 1, MaxRecordDepth: 1) },
        ["room-reads-met"] = () => new(RoomBoundary(), 3, -3, 5, -1) { Reading = new(MaxCandidatePatches: 4, MaxInspectedFaces: 4) },
        ["patches-over"] = () => new(RoomBoundary(), 3, -3, 5, -1) { Reading = new(MaxCandidatePatches: 3) },
        ["page-reads-over"] = () => Portal() with { Reading = new(MaxPageReads: 7) },
        ["record-reads-over"] = () => Portal() with { Reading = new(MaxRecordReads: 1) },
        ["record-depth-over"] = () => Portal() with { Reading = new(MaxRecordDepth: 0) },
        ["room-corners-over"] = () => new(RoomBoundary(), 3, -3, 5, -1) { Reading = new(MaxInspectedFaces: 3) },

        ["compile-limits-met"] = () => PortalWithin(new(MaxPieces: 1, MaxPieceVertices: 4, MaxFootprintCells: 64, MaxBoundFaces: 24, MaxPairChecks: 328, MaxTriangles: 10, MaxBoundCells: 27)),
        ["pieces-over"] = () => PortalWithin(new(MaxPieces: 0)),
        ["piece-corners-over"] = () => PortalWithin(new(MaxPieceVertices: 3)),
        ["footprint-cells-over"] = () => PortalWithin(new(MaxFootprintCells: 63)),
        ["bound-faces-over"] = () => PortalWithin(new(MaxBoundFaces: 23)),
        ["bound-cells-over"] = () => PortalWithin(new(MaxBoundCells: 26)),
        ["pair-checks-over"] = () => PortalWithin(new(MaxPairChecks: 327)),
        ["triangles-over"] = () => PortalWithin(new(MaxTriangles: 9)),
        ["candidate-cells-over"] = () => new(NativeSceneFixtures.Create("water-notch"), 0, 0, 2, 2) { CellMetres = 0.001f },

        ["scene-limits-met"] = () => Portal() with { Preparing = new(MaxSelectedResources: 14, MaxPatchScopes: 8, MaxPreparedFaces: 100) },
        ["selected-resources-over"] = () => Portal() with { Preparing = new(MaxSelectedResources: 13) },
        ["patch-scopes-over"] = () => Portal() with { Preparing = new(MaxPatchScopes: 4) },
        ["patch-scopes-spared-by-sharing"] = () => Portal() with { Preparing = new(MaxPatchScopes: 7) },
        ["prepared-faces-over"] = () => Portal() with { Preparing = new(MaxPreparedFaces: 99) },
    };

    static WaterCase Portal() => new(World(WaterFixtures.SeaConnectedCave(-5f)), 7, -3, 9, -1);
    static WaterCase PortalWithin(MapWaterCompileLimits limits) => Portal() with { Compiling = limits };
    internal static WaterCase RepeatedBorder()
    {
        var world = Coast(Third, 0, 12, 196);
        WaterFixtures.Surface(world.Document.Surfaces, "side-floor", MapSurfaceRole.SupportFloor, Third, 0, 130, 12, 138, (_, _) => -500);
        FoliageFixtures.Rehash(world.Document);
        return new(world, .25f, 40.25f, 3.75f, 45.75f);
    }

    internal static WaterCase EqualFloorOpenings() => new(World(WaterFixtures.SideBySidePortalOpenings()), 7, -3, 9, -1);

    internal static WaterCase SharedCornerOrHole(bool hole)
    {
        var world = Coast(Metre, 0, 2, 2);
        var bodies = world.Document.Water!.Bodies;
        var body = bodies[0];
        MapWaterRect[] rectangles = hole
            ? [new(0, 0, 4, 1), new(0, 1, 1, 3), new(3, 1, 4, 3), new(0, 3, 4, 4)]
            : [new(0, 0, 2, 2), new(2, 2, 4, 4)];
        var rings = rectangles.Select(r => new MapWaterRing(
            [MapLatticeAddress.Corner(r.MinX, r.MinZ), MapLatticeAddress.Corner(r.MaxX, r.MinZ),
             MapLatticeAddress.Corner(r.MaxX, r.MaxZ), MapLatticeAddress.Corner(r.MinX, r.MaxZ)])).ToArray();
        bodies[0] = body with { Domain = new(Metre with { CellUnitMetres = new(1, 2) }, [], rings) };
        return new(world, 0, 0, 2, 2);
    }

    static NativeSceneFixture World(MapDocument document) => new(document, WaterFixtures.Assets());
    static NativeSceneFixture World(PrefabFixture fixture) => new(fixture.Document, fixture.Assets);

    // A flat floor 2 m under the sea from lattice column minX to maxX.
    static NativeSceneFixture Coast(MapLatticeFrame frame, int minX, int maxX, int depth) =>
        World(WaterFixtures.ExteriorWater("coast", "sea", frame, minX, 0, maxX, depth, (_, _) => -200));

    // Patches of 21 1/3 m. Water and space end at x 42 2/3, the third patch is bare floor.
    static NativeSceneFixture ThreePatchCoast(bool hole = false)
    {
        MapDocument document = WaterFixtures.ExteriorWater("coast", "sea", Third, 0, 0, 140, 3, (_, _) => -200, new MapWaterRect(0, 0, 128, 3));
        document.Surfaces.Patches[new("coast-floor", 2, 0)].Records.Clear();
        if (hole) document.Surfaces.Patches[new("coast-floor", 1, 0)].SetPresent(57, 0, false);
        FoliageFixtures.Rehash(document);
        return World(document);
    }

    // The connected room water moved half out of the room, over x 2 to 6 beside the room's edge at x 4.
    static NativeSceneFixture RoomBoundary() => World(MapFoliageReferenceCases.Rebuilt(PrefabFixtures.RoomWater(connected: true),
        child => child is MapPrefabWaterChild water ? water with { Value = water.Value with { Domain = PrefabFixtures.Domain(2, 0, 6, 4) } } : child));

    // Third-metre cells over x -32000 to -31996 and z 31998 to 32000, with every record in the far patch.
    static NativeSceneFixture FarCoast()
    {
        var set = new MapSurfaceSet();
        WaterFixtures.Surface(set, "far-floor", MapSurfaceRole.SupportFloor, Third, -96000, 95994, -95988, 96000, (_, _) => -600);
        return Flooded(set, "far", Third, new(-96000, 95994, -95988, 96000), CaveFixtures.OpenTop);
    }

    // A metre floor with patches to x 64 and 70 under a third-metre roof with patches of 21 1/3 m. A floor patch asks
    // for the roof over its whole slot, and its roof ends exactly where the fourth roof patch begins.
    static NativeSceneFixture RoofedCoast()
    {
        var set = new MapSurfaceSet();
        WaterFixtures.Surface(set, "hall-floor", MapSurfaceRole.SupportFloor, Metre, 0, 0, 70, 2, (_, _) => -200);
        WaterFixtures.Surface(set, "hall-roof", MapSurfaceRole.Ceiling, Third, 0, 0, 210, 6, (_, _) => 300);
        return Flooded(set, "hall", Metre, new(0, 0, 70, 2), CaveFixtures.Ceiling("hall-roof"));
    }

    // One space over the floor "{space}-floor" and one sea at height 0, both over the same cells.
    static NativeSceneFixture Flooded(MapSurfaceSet set, string space, MapLatticeFrame frame, MapWaterRect cells, MapBoundRef upper)
    {
        string floor = space + "-floor";
        MapPatchKey anchor = set.Patches.Keys.First(k => k.SurfaceId == floor);
        WaterFixtures.Footprints(set, space, MapSpaceKind.Exterior, frame, cells.MinX, cells.MinZ, cells.MaxX, cells.MaxZ, CaveFixtures.Floor(floor), upper, anchor);
        MapWaterSet water = WaterFixtures.SeaAcrossTheOrigin().Water!;
        water.Bodies[0] = water.Bodies[0] with { Domain = new(frame, [cells], []), Covers = [new(space, anchor)] };
        return World(WaterFixtures.Document(set, water));
    }

    static NativeSceneFixture TileBorder()
    {
        NativeSceneFixture world = NativeSceneFixtures.Create("water-bent-border");
        world.Document.TileSize = 19;
        return world;
    }

    static NativeSceneFixture DiagonalPond()
    {
        NativeSceneFixture world = World(WaterFixtures.ExteriorWater("shore", "pond", Metre, 0, 0, 8, 8, (_, _) => -200));
        List<MapWaterBodyDoc> bodies = world.Document.Water!.Bodies;
        bodies[0] = bodies[0] with { Domain = new(Metre, [], [new(new[] { (0, 0), (5, 0), (0, 5) }.Select(c => MapLatticeAddress.Corner(c.Item1, c.Item2)).ToArray())]) };
        return world;
    }
}
