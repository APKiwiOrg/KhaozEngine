using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Terrain;
using KhaozEngine.Tests.MapDoc.Prefabs;
using KhaozEngine.Tests.MapDoc.Water;

namespace KhaozEngine.Tests.MapDoc.Foliage;

/// <summary>One plant query of the reference: a world, a layer and a small area.</summary>
internal sealed record PlantCase(FoliageFixture World, RectArea Area, string Layer = FoliageFixtures.LayerId)
{
    /// <summary>The support floor stands under a yaw.</summary>
    internal bool Turned { get; init; }
    internal MapQueryLimits? Limits { get; init; }
    internal MapPatchKey[] Unloaded { get; init; } = [];

    internal MapFoliageGenerationContext Capture(IMapSurfaceSource? source = null)
    {
        if (source is null && Unloaded.Length != 0)
            source = new FilteredSurfaceSource(MapDocumentSurfaceSource.Capture(World.Document), Unloaded);
        MapEffectiveResources? resources = source is null ? null : MapPrefabResolver.Expand(World.Document, World.Assets, new(), null, source);
        MapFoliageContextResult result = resources is null
            ? MapFoliageGenerationContext.Capture(World.Document, World.Assets, null, Limits)
            : MapFoliageGenerationContext.CaptureEffective(World.Document, World.Assets, resources, queryLimits: Limits);
        return result.Context ?? throw new InvalidOperationException("plant reference capture refused: " + result.Status);
    }
}

/// <summary>The boundary cases of the plant reference, in file order.</summary>
internal static class MapFoliageReferenceCases
{
    static readonly MapLatticeFrame Metre = FoliageFixtures.PositiveZMetre;

    internal static readonly OrderedDictionary<string, Func<PlantCase>> All = new(StringComparer.Ordinal)
    {
        ["bound-edge"] = () => new(Planted(SupportFixtures.Step().Surfaces, In("yard", 0.5f, 1, 0.5f), -1, -1, 4, 3, edge: 0.25f), new(-0.5f, -0.5f, 2.5f, 1.5f)),
        ["bound-past-the-window"] = () => BoundPastTheWindow(),
        ["bound-past-the-window-unavailable"] = () => BoundPastTheWindow() with { Unloaded = [new("lid", 2, 0)] },
        ["bound-past-the-window-in-rows"] = BoundPastTheWindowInRows,
        ["two-lattices"] = () => new(TwoLattices(), new(3, 1, 5, 3)),
        ["floor-ends-inside-a-cell"] = () => new(FloorOverFloor(), new(1, 1, 3, 3)),
        ["seam-line"] = SeamLine,
        ["stacked-by-surface"] = () => new(Stacked(On("floor-3")), new(0, 0, 2, 2)),
        ["stacked-by-space"] = () => new(Stacked(In("level-3", 35, 40, 40)), new(0, 0, 2, 2)),

        ["opening-and-link"] = () => new(Cave(In("chamber", 4.5f, 25, 3)), new(2.5f, 4.5f, 5.5f, 7.5f)),
        ["shaft-between-openings"] = () => new(Cave(In("shaft", 0, 25, 3)), new(3, 5, 5, 7)),
        ["portal-line"] = PortalLine,
        ["portal-line-of-a-room"] = RoomPortalLine,
        ["slope-leaves-the-band"] = () => new(Cave(In("chamber", 6, 1, 1)), new(2, 3.5f, 6, 5)),

        ["indoor-room"] = () => new(Yard(On("yard"), 0, 0, 8, 8, edge: 0.5f, rooms: [new("room", "outside", Ring((2, 2), (6, 2), (2, 6)))]), new(1.5f, 1.5f, 5, 5)),
        ["indoor-span"] = () => new(Planted(CaveFixtures.IndoorRow().Surfaces, On("plane-0"), 0, -2, 4, 4), new(0, -1, 2, 0)),
        ["nested-and-adjoining-rooms"] = () => new(Yard(In("hall", 1.2f, 1, 1), 0, 0, 8, 8, edge: 0.5f, indoors: false, rooms: NestedRooms(4)), new(1.5f, 0.5f, 6, 3.5f)),
        ["room-above-a-nested-room"] = () => new(Yard(In("hall", 1.2f, 1, 1), 0, 0, 8, 8, indoors: false, rooms: NestedRooms(3)), new(1.5f, 1, 3, 3)),
        ["room-over-a-chunk-border"] = () => new(Yard(On("yard"), 0, 0, 16, 8, edge: 0.5f, indoors: false, rooms: [new("room", "outside", Box(6, 1, 10, 4))]), new(7, 2, 9, 5)),
        ["room-wall-line"] = RoomWallLine,
        ["room-past-its-parent"] = () => new(HalfOwnedYard(), new(3, 2, 5, 3)),
        ["room-past-its-parent-beside"] = () => new(HalfOwnedYard(), new(2, 2, 4, 3)),

        ["ceiling"] = () => new(Pocket(2, 2, 0.5f), new(2.25f, 0.25f, 3.75f, 1.25f)),
        ["ceiling-hole"] = () => new(Pocket(2, 2, 0), new(1, 1.25f, 2, 2)),
        ["neighbour-refuses"] = () => new(Pocket(3, 3, 0.5f), new(2, 1, 3, 2)),
        ["neighbour-not-asked"] = () => new(Pocket(3, 3, 0.5f), new(2, 2, 3, 3)),
        ["hole"] = () => new(Yard(On("yard"), 0, 0, 6, 6, edge: 0.5f, holes: [(2, 2), (3, 3)]), new(1.5f, 1.5f, 4.5f, 4.5f)),
        ["hole-in-a-footprint"] = () => new(Yard(In("outside", 1.2f, 1, 1), 0, 0, 6, 6, holes: [(2, 2)], ownHoles: true), new(1.5f, 1.5f, 3.5f, 3.5f)),

        ["chunk-border"] = () => new(Yard(On("yard"), 0, 0, 16, 16, edge: 0.5f, bare: [(8, 7), (6, 8)]), new(7, 7, 9, 9)),
        ["negative-coordinates"] = () => new(Yard(In("outside", 1.2f, 1, 1), -8, -8, 8, 8, edge: 0.5f, bare: [(-1, -2), (0, 1)]), new(-1.5f, -1.5f, 1.5f, 1.5f)),
        ["far-from-origin"] = FarFromOrigin,

        ["legacy-by-space"] = () => new(Planted(LegacyExteriorFixtures.Row("tagged").Surfaces, In("world", 7, 8, 1), 0, -2, 5, 3, edge: 0.25f), new(0, -1, 4.5f, 0)),
        ["legacy-by-surface"] = () => new(Planted(LegacyExteriorFixtures.Row("tagged").Surfaces, On("plane-0"), 0, -2, 5, 3, edge: 0.25f), new(0, -1, 4.5f, 0)),
        ["legacy-absent-cell"] = () => new(Planted(LegacyExteriorFixtures.Row("hole").Surfaces, In("world", 7, 8, 1), 0, -2, 5, 3), new(1, -1, 4, 0)),

        ["solid-and-roof-owners"] = () => Cleared(new(1.5f, -3.5f, 3.5f, -1.5f), FoliageFixtures.SurfaceLayer),
        ["door-mask-and-room"] = () => Cleared(new(0, -4, 4, 0), FoliageFixtures.BridgeLayer),
        ["upper-room-by-space"] = () => Cleared(new(0.5f, -2, 3.5f, -0.5f), FoliageFixtures.RoomLayer),
        ["mask-on-a-cave-floor"] = () => Cleared(new(0, -1.5f, 1.5f, 0), FoliageFixtures.CaveLayer),

        ["turned-footprint"] = () => TurnedCave(On("a/flooded-floor")),
        ["turned-footprint-by-space"] = () => TurnedCave(In("a/flooded", -49.8f, 1, 1)),
        ["turned-room"] = TurnedRoom,
        ["turned-neighbour"] = () => new(FoliageFixtures.YawedNeighbour(), new(95, -15, 96, -13)),

        ["zero-density"] = () => new(Yard(In("outside", 1.2f, 1, 1), 0, 0, 6, 6, density: (x, _) => (byte)(x < 12 ? 0 : 240)), new(2, 2, 4, 3)),
        ["ambiguous-at-zero-density"] = () => new(Slabs(0), new(0, 0, 1, 1)),

        ["ambiguous"] = () => new(Slabs(240), new(-0.5f, 0, 1, 1)),
        ["unavailable-patch"] = () => new(Yard(On("yard"), 52, 0, 70, 4, originX: 48, owned: 52), new(60, 1, 62, 2)) { Unloaded = [new("yard", 1, 0)] },
        ["unavailable-patch-out-of-reach"] = () => new(Yard(On("yard"), 52, 0, 70, 4, originX: 48, owned: 52), new(54, 1, 56, 2)) { Unloaded = [new("yard", 1, 0)] },
        ["unavailable-patch-behind-a-record"] = () => new(Yard(On("yard"), 52, 0, 70, 4, originX: 48), new(54, 1, 56, 2)) { Unloaded = [new("yard", 1, 0)] },
        ["tiny-coordinates"] = () => TinyCoordinates(-24),
        ["tiny-coordinates-overflow"] = () => TinyCoordinates(-37),
        ["stacked-limits-met"] = () => StackedWithin(new(MaxInspectedFaces: 32, MaxSupportIntersections: 8)),
        ["faces-over"] = () => StackedWithin(new(MaxInspectedFaces: 31)),
        ["intersections-over"] = () => StackedWithin(new(MaxSupportIntersections: 7)),
        ["room-limits-met"] = () => RoomsWithin(new(MaxInspectedFaces: 14, MaxRecordReads: 8, MaxRecordDepth: 1)),
        ["room-corners-over"] = () => RoomsWithin(new(MaxInspectedFaces: 13)),
        ["window-records-over"] = WindowRecordsOver,
        ["record-depth-over"] = () => RoomsWithin(new(MaxRecordDepth: 0)),
    };

    static RoomSpec[] NestedRooms(float closetTop) =>
        [new("hall", "outside", Box(1, 1, 5, 5)), new("closet", "hall", Box(2, 2, 3, 4), closetTop), new("store", "outside", Box(5, 1, 7, 5))];

    internal static PlantCase WorkCase(float spacing, bool roomBound) =>
        new(Yard(roomBound ? In("room", 1.2f, 1, 1) : On("yard"), 0, 0, 8, 8, edge: 0.5f,
            indoors: false, spacing: spacing, rooms: [new("room", "outside", Box(0, 0, 8, 8))]), new(0, 0, 8, 8));

    internal static PlantCase CellWorkCase(float spacing, bool room, bool bySpace = false) =>
        new(Yard(bySpace ? In("outside", 0, 1, 2) : On("yard"), 16, 16, 32, 32, indoors: false,
            spacing: spacing, rooms: room ? [new("room", "outside", Box(19, 19, 20, 20))] : null),
            new(16, 16, 24, 24));

    internal static PlantCase CellBandCase()
    {
        var set = Floor("yard", 16, 16, 24, 24, (x, _) => x == 16 ? 100 : 200);
        Own(set, "outside", "yard");
        return new(Planted(set, In("outside", 0.75f, 0, 0.5f), 16, 16, 8, 8), new(16, 16, 24, 24));
    }

    internal static PlantCase CellNumericCase()
    {
        var set = Floor("yard", 0, 0, 8, 8, (x, _) => 100 + (int)x);
        Own(set, "outside", "yard");
        return new(Planted(set, On("yard"), 0, 0, 8, 8), new(0, 0, 8, 8));
    }

    internal static PlantCase FlatCellCase(int minX, int minZ, bool negativeRows)
    {
        const int size = 8;
        var set = new MapSurfaceSet();
        var frame = Metre with { RowDirection = negativeRows ? MapRowDirection.NegativeZ : MapRowDirection.PositiveZ };
        int firstRow = negativeRows ? -minZ - size : minZ;
        WaterFixtures.Surface(set, "yard", MapSurfaceRole.SupportFloor, frame, minX, firstRow, minX + size, firstRow + size, (_, _) => 0);
        Own(set, "outside", "yard");
        return new(Planted(set, On("yard"), minX, minZ, size, size), new(minX, minZ, minX + size, minZ + size));
    }

    internal static PlantCase CellTopologyCase(string topology)
    {
        var world = Yard(On("yard"), 16, 16, 24, 24, holes: topology == "opening" ? [(19, 19)] : null);
        var set = world.Document.Surfaces;
        var patch = set.Patches.Values.Single();
        switch (topology)
        {
            case "opening":
                patch.Records.Add(new MapHorizontalOpening("opening", patch.Key, [19 * 64 + 19]));
                break;
            case "portal":
                var band = CaveFixtures.Edge("mouth-floor", "yard", 17, 17, 18, 17);
                var mouth = new MapRecordRef("mouth", patch.Key);
                var side = new MapRecordRef("side", patch.Key);
                var exterior = patch.Records.OfType<MapSpaceDoc>().Single();
                var footprint = patch.Records.OfType<MapSpaceFootprint>().Single();
                patch.Records[patch.Records.IndexOf(exterior)] = exterior with { Portals = [new(mouth, MapSide.Front)] };
                patch.Records[patch.Records.IndexOf(footprint)] = footprint with { SlotCells = footprint.SlotCells.Where(s => s / 64 >= 17).ToArray() };
                patch.Records.Add(new MapSpaceDoc(side.Id, MapSpaceKind.Exterior, null, null, [], [], [new(mouth, MapSide.Back)], []));
                patch.Records.Add(footprint with { Id = "side-floor", Space = side, SlotCells = footprint.SlotCells.Where(s => s / 64 < 17).ToArray() });
                patch.Records.Add(band);
                patch.Records.Add(new MapCavePortal(mouth.Id, footprint.Space, side,
                    CaveFixtures.Vertices("yard", 17, 17, 18, 17), new(band.Id, patch.Key), null));
                break;
            case "second-floor":
                WaterFixtures.Surface(set, "high", MapSurfaceRole.SupportFloor, Metre, 17, 17, 18, 18, (_, _) => 300);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(topology));
        }
        FoliageFixtures.Rehash(world.Document);
        return new(world, new(16, 16, 24, 24));
    }

    // The chunk [80, 88) reads to x 123.01, inside the 10 m cell [120, 130]. Its ceiling patch from x 128 is reached
    // through that cell's bound only.
    static PlantCase BoundPastTheWindow() => new(Hall(Metre, 7, 0, 14, 1, 80, 0), new(80, 1, 82, 2));

    // The same at the low end of rows that advance negative Z. The chunk [-108, -100) reads to row 64.99, inside the
    // cell of rows 60 to 70, and the ceiling patch below row 64 is reached through its bound only.
    static PlantCase BoundPastTheWindowInRows() => new(Hall(MapLatticeFrame.ImportedMetreCentimetre, 0, 6, 1, 15, 0, -108), new(1, -102, 2, -100));

    static FoliageFixture Hall(MapLatticeFrame frame, int minX, int minZ, int maxX, int maxZ, float originX, float originZ)
    {
        MapLatticeFrame wide = frame with { CellUnitMetres = new(10, 1) };
        var set = new MapSurfaceSet();
        WaterFixtures.Surface(set, "wide", MapSurfaceRole.SupportFloor, wide, minX, minZ, maxX, maxZ, (x, z) => (int)(x + z) * 5);
        WaterFixtures.Surface(set, "lid", MapSurfaceRole.Ceiling, frame, 10 * minX, 10 * minZ, 10 * maxX, 10 * maxZ, (_, _) => 400);
        WaterFixtures.Footprints(set, "hall", MapSpaceKind.Cave, wide, minX, minZ, maxX, maxZ, CaveFixtures.Floor("wide"), CaveFixtures.Ceiling("lid"), new("wide", 0, 0));
        return Planted(set, In("hall", 1, 2, 2), originX, originZ, 8, 8);
    }

    // A metre floor to x 4 and a third-metre floor from there, both in one space.
    static FoliageFixture TwoLattices()
    {
        MapSurfaceSet set = Floor("coarse", 0, 0, 4, 4, (x, z) => (int)(5 * x - 3 * z));
        WaterFixtures.Surface(set, "fine", MapSurfaceRole.SupportFloor, Third, 12, 0, 24, 12, (x, z) => (int)(4 * x + z));
        Own(set, "yard", "coarse", "fine");
        return Planted(set, In("yard", 0.5f, 1, 1), 0, 0, 8, 8, edge: 0.5f);
    }

    // The third-metre floor lies 0.3 m above x 4/3 to 7/3, so its border cuts through metre cells.
    static FoliageFixture FloorOverFloor()
    {
        MapSurfaceSet set = Floor("low", 0, 0, 4, 4, (x, z) => (int)(5 * x - 3 * z));
        WaterFixtures.Surface(set, "high", MapSurfaceRole.SupportFloor, Third, 4, 4, 7, 7, (_, _) => 90);
        Own(set, "yard", "low", "high");
        return Planted(set, In("yard", 0.5f, 1, 1), 0, 0, 8, 8, edge: 0.25f);
    }

    static PlantCase SeamLine()
    {
        // Rows of "south" advance negative Z, so both floors own the line z 4 at one height and only the seam joins them.
        MapSurfaceSet set = Floor("north", 0, 4, 4, 8, (x, _) => 100 + 10 * (int)x);
        WaterFixtures.Surface(set, "south", MapSurfaceRole.SupportFloor, MapLatticeFrame.ImportedMetreCentimetre, 0, -4, 4, 0, (x, _) => 100 + 10 * (int)x);
        Own(set, "yard", "north", "south");
        var pairs = Enumerable.Range(0, 5).Select(x => (CaveFixtures.Vertex("north", x, 4), CaveFixtures.Vertex("south", x, -4))).ToArray();
        MapPatchKey north = new("north", 0, 0), south = new("south", 0, -1);
        set.Patches[north].Records.Add(new MapSurfaceSeam("joint", new(north, pairs[0].Item1, pairs[^1].Item1), new(south, pairs[0].Item2, pairs[^1].Item2), pairs));
        return new(Planted(set, In("yard", 1.2f, 1, 1), 0, 0, 8, 8, spacing: SpacingOnto(4, 8, 4)), new(1, 3.5f, 3, 4.5f));
    }

    static PlantCase PortalLine()
    {
        // The upper floor at 10 m lies above the band, so on the mouth line z 3 only the portal reaches the cave floor.
        float spacing = SpacingOnto(7, 6, 3);
        return new(Cave(In("outside", 8.5f, 1, 1), spacing), new(2, 2.5f, 6, MathF.BitIncrement(3)));
    }

    internal static PlantCase PortalWithRoom()
    {
        PlantCase portal = PortalLine();
        AddRooms(portal.World, new("outer", 0, 0), new RoomSpec("side-room", "outside", Box(0, 0, 1, 1), 14));
        return portal;
    }

    static PlantCase RoomPortalLine()
    {
        // The door line z -2 ends the room, and only there the portal reaches the exterior floor 2 m below.
        PrefabFixture f = PrefabFixtures.Create();
        f.Document.Prefabs = new(1, 1, f.Document.Prefabs!.Instances.Select(i => i with { Transform = new(new(0, 0, -2), 0, 1) }).ToArray(), []);
        var layer = FoliageFixtures.AcceptanceLayer("cover", In("a/room", 0.2f, 3, 1), 0, -8, 0.25f, 33, 33, false, 0, [], [], [], []);
        return new(Painted(f, FoliageComparisonFixtures.Change(layer, l => l["spacing"] = SpacingOnto(4, -5, -2, seed: 29))), new(0.5f, -3, 3.5f, -1), "cover");
    }

    static PlantCase RoomWallLine()
    {
        // One candidate stands exactly on the wall z 3 that the two rooms share.
        FoliageFixture f = Yard(On("yard"), 0, 0, 8, 8, indoors: false, spacing: SpacingOnto(6, 6, 3),
            rooms: [new("south", "outside", Box(1, 1, 5, 3)), new("north", "outside", Box(1, 3, 5, 5))]);
        return new(f, new(2, 2.5f, 4, 3.5f));
    }

    static FoliageFixture HalfOwnedYard() => Yard(On("yard"), 0, 0, 8, 6, indoors: false, owned: 4, rooms: [new("room", "outside", Box(2, 1, 6, 4))]);

    internal static FoliageFixture Pocket(int holeX, int holeZ, float edge)
    {
        MapSurfaceSet set = FoliageFixtures.Pocket();
        MapSurfacePatch lid = set.Patches[new("lid", 0, 0)];
        lid.SetPresent(2, 2, true);
        lid.SetPresent(holeX, holeZ, false);
        return Planted(set, In("pocket", 0.5f, 1, 1), 0, 0, 8, 8, edge, spacing: 0.25f);
    }

    static PlantCase FarFromOrigin()
    {
        // Half-metre floor and third-metre roof over x 32000 to 32001 and z -32000 to -31999, footprint on the roof lattice.
        var set = new MapSurfaceSet();
        set.Refs.Add(MixedResolutionFixtures.Surface("half", 2, MapSurfaceRole.SupportFloor));
        set.Refs.Add(MixedResolutionFixtures.Surface("third", 3, MapSurfaceRole.Ceiling));
        MapSurfacePatch floor = MixedResolutionFixtures.Patch(new("half", 1000, -1000), 2, 2, (x, z) => 7 * x + 3 * z);
        MapSurfacePatch roof = MixedResolutionFixtures.Patch(new("third", 1500, -1500), 3, 3, (_, _) => 900);
        set.Patches.Add(floor.Key, floor);
        set.Patches.Add(roof.Key, roof);
        MixedResolutionFixtures.Room(floor, "box", "box-cells", MapSpaceKind.Exterior, roof.Key, [0, 1, 2, 64, 65, 66, 128, 129, 130], "half", "third");
        FoliageFixture f = Planted(set, On("half"), 32000, -32000, 8, 8, edge: 0.25f, spacing: 0.25f, indoors: false);
        AddRooms(f, floor.Key, new RoomSpec("nook", "box", new(Metre with { CellUnitMetres = new(1, 2) }, [new(64000, -64000, 64001, -63999)], [])));
        return new(f, new(32000, -32000, 32001, -31999));
    }

    // The acceptance cave with its boulder, canopy, door mask and seep mask, under an edge fade that asks their neighbours.
    static PlantCase Cleared(RectArea area, string layer)
    {
        FoliageFixture f = FoliageFixtures.Cave();
        f.Document.Foliage = new(1, f.Document.Foliage!.Layers.Select(l => FoliageFixtures.ClearanceLayer(l, edge: 0.5f)).ToArray());
        return new(f, area, layer);
    }

    static PlantCase TurnedCave(MapSupportBinding support)
    {
        FoliageFixture f = FoliageFixtures.PrefabCaves();
        MapPrefabSet prefabs = f.Document.Prefabs!;
        f.Document.Prefabs = new(1, 1, prefabs.Instances.Select(i => i.Id == "a" ? i with { Transform = new(new(6.25f, 0, -5.125f), 0.371f, 1.25f) } : i).ToArray(), []);
        MapFoliageLayer flood = f.Document.Foliage!.Layers.Single(l => l.Id == FoliageFixtures.FloodLayer);
        f.Document.Foliage = new(1, [FoliageFixtures.ClearanceLayer(flood, support: support, edge: 0.5f)]);
        return new(f, new(5, -8, 8, -5), FoliageFixtures.FloodLayer) { Turned = true };
    }

    static PlantCase TurnedRoom()
    {
        PrefabFixture f = PrefabFixtures.PlacedPrisms("nested", 1.25f, far: false);
        var layer = FoliageFixtures.AcceptanceLayer("cover", In("a/room", 5.2f, 1, 1), 8, -12, 0.25f, 65, 65, false, 0, [], [], [], []);
        return new(Painted(f, FoliageFixtures.ClearanceLayer(layer, edge: 0.5f)), new(9.5f, -5.5f, 12, -3), "cover") { Turned = true };
    }

    static FoliageFixture Slabs(byte density) =>
        Planted(SupportFixtures.EqualSlabs(secondIsPaint: false).Surfaces, In("room", 0.2f, 1, 1), -1, -1, 4, 4, density: (_, _) => density);

    // Two candidates per axis beside the origin. Smaller coordinates carry more binary digits into the exact values.
    static PlantCase TinyCoordinates(int exponent)
    {
        float spacing = MathF.ScaleB(1, exponent);
        return new(Yard(On("yard"), 0, 0, 4, 4, spacing: spacing), new(0, 0, 2 * spacing, 2 * spacing));
    }

    static FoliageFixture Stacked(MapSupportBinding support) => Planted(SupportFixtures.EightStacked().Surfaces, support, 0, 0, 4, 4, edge: 0.25f);

    static PlantCase StackedWithin(MapQueryLimits limits) => new(Stacked(In("level-3", 35, 40, 40)), new(0.5f, 0.5f, 1.5f, 1.5f)) { Limits = limits };

    static PlantCase RoomsWithin(MapQueryLimits limits) =>
        new(Yard(On("yard"), 0, 0, 8, 8, indoors: false, rooms: NestedRooms(4)), new(1.5f, 1.5f, 3.5f, 2.5f)) { Limits = limits };

    static PlantCase WindowRecordsOver()
    {
        var plants = RoomsWithin(new(MaxRecordReads: 0));
        var document = plants.World.Document;
        var patch = document.Surfaces.Patches.Values.Single();
        while (patch.Records.Count <= MapEffectiveSurfaceSource.MaxWindowRecords)
            patch.Records.Add(new MapSpaceDoc($"extra-{patch.Records.Count:D4}", MapSpaceKind.Cave, null, null, [], [], [], []));
        FoliageFixtures.Rehash(document);
        return plants;
    }

    static FoliageFixture Cave(MapSupportBinding support, float spacing = 0.5f) =>
        Planted(CaveFixtures.RampChamberShaft().Surfaces, support, 0, 0, 8, 8, spacing: spacing);

    /// <summary>One uneven metre floor "yard" in exterior "outside", with rooms, missing cells and cells without underlay.</summary>
    static FoliageFixture Yard(MapSupportBinding support, int minX, int minZ, int maxX, int maxZ, float edge = 0, bool indoors = true,
        RoomSpec[]? rooms = null, (int X, int Z)[]? holes = null, bool ownHoles = false, (int X, int Z)[]? bare = null,
        int? owned = null, float? originX = null, float spacing = 0.5f, Func<int, int, byte>? density = null)
    {
        MapSurfaceSet set = Floor("yard", minX, minZ, maxX, maxZ, (x, z) => 100 + (int)(((3 * x + 5 * z) % 7 + 7) % 7) * 4);
        foreach (var (x, z) in holes ?? []) Edit(set, x, z, (patch, cx, cz) => patch.SetPresent(cx, cz, false));
        foreach (var (x, z) in bare ?? []) Edit(set, x, z, (patch, cx, cz) => patch.Cells[cz * patch.Width + cx] = patch.Cells[cz * patch.Width + cx] with { Underlay = 0 });
        Own(set, "outside", (x, _, present) => (present || ownHoles) && x < (owned ?? maxX), "yard");
        FoliageFixture f = Planted(set, support, originX ?? minX, minZ, maxX - minX, maxZ - minZ, edge, indoors, spacing, density);
        if (rooms is not null) AddRooms(f, f.Document.Surfaces.Patches.Keys.First(), rooms);
        return f;

        void Edit(MapSurfaceSet surfaces, int x, int z, Action<MapSurfacePatch, int, int> edit)
        {
            MapSurfacePatch patch = surfaces.Patches[MapPatchKey.ForCell("yard", x, z)];
            edit(patch, (int)(x - patch.Key.SlotX * MapPatchKey.SlotCells) - patch.CellMinX, (int)(z - patch.Key.SlotZ * MapPatchKey.SlotCells) - patch.CellMinZ);
        }
    }

    sealed record RoomSpec(string Id, string Parent, MapWaterDomainDoc Domain, float Top = 4);
    static MapWaterDomainDoc Box(int minX, int minZ, int maxX, int maxZ) => new(Metre, [new(minX, minZ, maxX, maxZ)], []);
    static MapWaterDomainDoc Ring(params (int X, int Z)[] corners) => new(Metre, [], [new(corners.Select(c => MapLatticeAddress.Corner(c.X, c.Z)).ToArray())]);

    static void AddRooms(FoliageFixture f, MapPatchKey anchor, params RoomSpec[] rooms)
    {
        MapSurfacePatch patch = f.Document.Surfaces.Patches[anchor];
        foreach (var (id, parent, domain, top) in rooms)
        {
            patch.Records.Add(new MapSpaceDoc(id, MapSpaceKind.Room, new(parent, anchor), null, [], [], [], []));
            patch.Records.Add(new MapPrismDomain(id + "-prism", 1, new(id, anchor), new(parent, anchor), "", "storey", domain, -1, top));
        }
        f.Document.BuildingIntent = new(1, [], [], [], []) { Storeys = [new(1, "storey", "Storey", null)] };
        FoliageFixtures.Rehash(f.Document);
    }

    static MapLatticeFrame Third => Metre with { CellUnitMetres = new(1, 3) };

    static MapSurfaceSet Floor(string id, int minX, int minZ, int maxX, int maxZ, Func<long, long, int> height)
    {
        var set = new MapSurfaceSet();
        WaterFixtures.Surface(set, id, MapSurfaceRole.SupportFloor, Metre, minX, minZ, maxX, maxZ, height);
        return set;
    }

    static void Own(MapSurfaceSet set, string space, params string[] floors) => Own(set, space, (_, _, present) => present, floors);

    // One open-topped footprint per floor patch, all of one exterior space.
    static void Own(MapSurfaceSet set, string space, Func<long, long, bool, bool> owned, params string[] floors)
    {
        MapPatchKey anchor = set.Patches.Keys.First(k => k.SurfaceId == floors[0]);
        set.Patches[anchor].Records.Add(new MapSpaceDoc(space, MapSpaceKind.Exterior, null, null, [], [], [], []));
        foreach (MapSurfacePatch patch in set.Patches.Values.Where(p => floors.Contains(p.Key.SurfaceId)))
        {
            int[] cells = Enumerable.Range(0, patch.Depth).SelectMany(z => Enumerable.Range(0, patch.Width).Select(x => (X: x, Z: z)))
                .Where(c => owned(patch.Key.SlotX * MapPatchKey.SlotCells + patch.CellMinX + c.X, patch.Key.SlotZ * MapPatchKey.SlotCells + patch.CellMinZ + c.Z, patch.IsPresent(c.X, c.Z)))
                .Select(c => (patch.CellMinZ + c.Z) * MapPatchKey.SlotCells + patch.CellMinX + c.X).ToArray();
            if (cells.Length != 0)
                patch.Records.Add(new MapSpaceFootprint(FormattableString.Invariant($"{patch.Key.SurfaceId}-cells-{patch.Key.SlotX}-{patch.Key.SlotZ}"),
                    new(space, anchor), patch.Key, cells, CaveFixtures.Floor(patch.Key.SurfaceId), CaveFixtures.OpenTop));
        }
    }

    // A 0.25 m raster makes a chunk 8 m wide, so a case prepares little more than its window.
    static FoliageFixture Planted(MapSurfaceSet set, MapSupportBinding support, float originX, float originZ, int metresX, int metresZ,
        float edge = 0, bool indoors = true, float spacing = 0.5f, Func<int, int, byte>? density = null)
    {
        int width = 4 * metresX + 1, depth = 4 * metresZ + 1;
        density ??= (x, z) => (byte)(255 - (7 * x + 13 * z) % 48);
        byte[] bytes = Enumerable.Range(0, width * depth).Select(i => density(i % width, i / width)).ToArray();
        MapFoliageLayer layer = FoliageFixtures.Layer(FoliageFixtures.LayerId, support, originX, originZ, 0.25f, width, depth, bytes, []);
        return FoliageComparisonFixtures.Set(FoliageFixtures.Wrapped(set, support, originX, originZ, 1, 1),
            FoliageFixtures.ClearanceLayer(FoliageComparisonFixtures.Change(layer, l => l["spacing"] = spacing), edge: edge, indoors: indoors));
    }

    // Every floor cell takes underlay 10, in the document and in its prefab.
    static FoliageFixture Painted(PrefabFixture f, MapFoliageLayer layer)
    {
        f = Rebuilt(f, child => child is MapPrefabSurfaceChild surface ? surface with { Patches = surface.Patches.Select(p => Paint(p.Clone())).ToArray() } : child);
        foreach (MapSurfacePatch patch in f.Document.Surfaces.Patches.Values) Paint(patch);
        f.Document.Foliage = new(1, [layer]);
        FoliageFixtures.Rehash(f.Document);
        return new(f.Document, f.Assets);

        static MapSurfacePatch Paint(MapSurfacePatch patch)
        {
            for (int i = 0; i < patch.Cells.Length; i++) patch.Cells[i] = patch.Cells[i] with { Underlay = 10 };
            return patch;
        }
    }

    /// <summary>The fixture with every child of its prefab "hut" passed through <paramref name="change"/>.</summary>
    internal static PrefabFixture Rebuilt(PrefabFixture f, Func<MapPrefabChild, MapPrefabChild> change)
    {
        MapPrefabAsset asset = f.Assets.GetPrefab("hut");
        MapAssetClosure assets = PrefabFixtures.LoadAssets(MapPrefabFile.Write(asset with { Children = asset.Children.Select(change).ToArray() }), true);
        string digest = assets.GetResource("hut").Reference.Sha256;
        f.Document.Prefabs = new(1, 1, f.Document.Prefabs!.Instances.Select(i => i with { ResourceSha256 = digest }).ToArray(), []);
        f.Document.NativeAssets = assets.Roots.ToList();
        return new(f.Document, assets);
    }

    static MapSupportBinding In(string space, float y, float below, float above) => new(MapSupportBindingKind.Space, null, space, y, below, above);
    static MapSupportBinding On(string surface) => FoliageFixtures.Surface(surface);

    // The spacing that puts candidate (x, z) of the layer's seed exactly on a world line of constant Z.
    static float SpacingOnto(int x, int z, float line, int seed = 17)
    {
        float At(float spacing) => GroundCoverDistribution.Prepare(new() { Seed = seed, Spacing = spacing, Models = [new("reed-a", 1)] })
            .Evaluate(x, z, _ => new(null)).Candidate.WorldZ;
        float spacing = line / At(1);
        for (int i = 0; i < 8; i++) spacing = MathF.BitDecrement(spacing);
        for (int i = 0; i < 17; i++, spacing = MathF.BitIncrement(spacing))
            if (At(spacing) == line) return spacing;
        throw new InvalidOperationException("no spacing puts the candidate on the line");
    }
}
