using System;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.MapDoc.Water;

namespace KhaozEngine.Tests.WorldData.MapScenes;

public enum BorderCase
{
    WallFarBefore, WallJustBefore, WallInside, WallBesideOnZ, WallAtTheCorner,
    RowFarBefore, RowJustBefore, TurnedFarBefore, TurnedJustBefore, TurnedAndScaled, TurnedAcross, ScaledBeside,
    FloorFarBefore, FloorJustBefore, RingOfTheNextPatch, SeatBesideTheWindow, StripUnderATree, TwoPaintedBuildings,
}

/// <summary>Windows that end beside a patch. The search of a window looks one cell further than the window, so it finds some of these patches.</summary>
internal static class MapScenesBorders
{
    internal const string Floor = "far", Third = "far-ledge", Wall = "rim", Ring = "next-room-domain", Painted = "exterior";

    internal static (string Map, MapDocument Document, MapAssetClosure Assets, MapSceneScope Window) Build(BorderCase border)
    {
        var (document, assets, _) = MapScenesBuilder.Build(border == BorderCase.TwoPaintedBuildings ? "yard" : "shore");
        MapSceneScope window = border switch
        {
            BorderCase.WallFarBefore => Walled(document, 1, -1.5f, 1278.5f, -.25f),
            BorderCase.WallJustBefore => Walled(document, 1, -1.5f, 1279.5f, -.25f),
            BorderCase.WallInside => Walled(document, 1, -1.5f, 1280.5f, -.25f),
            BorderCase.WallBesideOnZ => Walled(document, 1, .5f, 1283, 2),
            BorderCase.WallAtTheCorner => Walled(document, 1, .5f, 1279.5f, 2),
            BorderCase.RowFarBefore => Row(document, 0, 1, 126.5f, -2),
            BorderCase.RowJustBefore => Row(document, 0, 1, 127.5f, -2),
            BorderCase.TurnedFarBefore => Row(document, Math.PI / 4, 1, 76, -100),
            BorderCase.TurnedJustBefore => Row(document, Math.PI / 4, 1, 84, -100),
            BorderCase.TurnedAndScaled => Row(document, Math.PI / 4, 2, 165, -200),
            BorderCase.TurnedAcross => Across(document),
            BorderCase.ScaledBeside => Beside(document),
            BorderCase.FloorFarBefore => Alone(document, 1278.5f),
            BorderCase.FloorJustBefore => Alone(document, 1279.5f),
            BorderCase.RingOfTheNextPatch => MovedRing(document),
            BorderCase.SeatBesideTheWindow => Seat(document),
            BorderCase.StripUnderATree => Strip(document),
            _ => Paints(document),
        };
        MapScenesBuilder.Seal(document);
        return (border == BorderCase.TwoPaintedBuildings ? "yard" : "shore", document, assets, window);
    }

    /// <summary>A wall on a floor that the window reads for the space around the outdoor space.</summary>
    static MapSceneScope Walled(MapDocument document, float x, float z, float endX, float endZ)
    {
        MapSurfacePatch far = new MapScenesFarPatch(document).Far;
        MapBoundaryChain Chain(string id, int height) => new(id, MapChainKind.Authored, null, [.. Edge(Floor, 1280).Select(v => v with { HeightUnits = height })]);
        far.Records.AddRange([Chain("rim-low", 100), Chain("rim-high", 200),
            new MapWallStrip(Wall, new("rim-low", far.Key), new("rim-high", far.Key), MapStripFacing.TwoSided, far.Cells[0].Underlay)]);
        return MapScenesWindow.Create(x, z, endX, endZ);
    }

    /// <summary>A floor with one patch in the window and one behind it, which nobody else names. That one names a third floor.</summary>
    static MapSceneScope Row(MapDocument document, double yaw, double scale, float endX, float z)
    {
        var (_, next, third) = Next(document);
        next.Records.Add(new MapBoundaryChain("third-edge", MapChainKind.SurfaceEdge, third.Key, Edge(third.Key.SurfaceId, 1280)));
        document.NativeResourceTransforms = [Pose(MapPrefabChildKind.Surface, Floor, 0, yaw, scale)];
        return MapScenesWindow.Create(0, z, endX, 1);
    }

    /// <summary>The patch lies fifty metres beside the long side of the window, in the box that the turned floor is searched by.</summary>
    static MapSceneScope Across(MapDocument document)
    {
        Row(document, Math.PI / 4, 1, 0, -2);
        return MapScenesWindow.Create(40.25f, -41.75f, 140.25f, -39.75f);
    }

    /// <summary>The patch begins more than six metres beside the window, which is less than one of its cells.</summary>
    static MapSceneScope Beside(MapDocument document)
    {
        Row(document, 0, 8, 1, -2);
        return MapScenesWindow.Create(1017, -1, 1017.5f, -.5f);
    }

    /// <summary>No patch of the floor beside the window touches it, and nobody names that floor.</summary>
    static MapSceneScope Alone(MapDocument document, float endX)
    {
        Next(document);
        return MapScenesWindow.Create(1270, -2, endX, 1);
    }

    /// <summary>The patch behind the window stores a ring over the window, and its pose puts it far away.</summary>
    static MapSceneScope MovedRing(MapDocument document)
    {
        var (near, next, _) = Next(document);
        MapScenesBuilder.AddRoom(next, new("outside", near.Key), "next-room", "lower-storey", new(80, 0, 84, 2), 1, 3.5f);
        document.NativeResourceTransforms = [Pose(MapPrefabChildKind.Record, Ring, 1280, 0, 1)];
        return MapScenesWindow.Create(0, -2, 127.5f, 1);
    }

    static (MapSurfacePatch Near, MapSurfacePatch Next, MapSurfacePatch Third) Next(MapDocument document)
    {
        var beside = new MapScenesFarPatch(document);
        MapSurfacePatch next = beside.Far, near = beside.Near;
        document.Surfaces.Patches.Remove(next.Key);
        next.Key = new(Floor, 2, 0);
        next.Records.Clear();
        document.Surfaces.Patches.Add(next.Key, next);
        int outside = near.Records.FindIndex(r => r.Id == "outside");
        near.Records[outside] = (MapSpaceDoc)near.Records[outside] with { Parent = null };
        beside.Add(Floor, MapSurfaceRole.SupportFloor, 0, 100);
        return (near, next, document.Surfaces.Patches[new(Third, 20, 0)]);
    }

    /// <summary>The search around a tree looks further than the window, and finds a patch that names another floor.</summary>
    static MapSceneScope Seat(MapDocument document)
    {
        var perch = new MapSurfaceSet();
        WaterFixtures.Surface(perch, "perch", MapSurfaceRole.SupportFloor, WaterFixtures.Frame, 60, 0, 64, 2, (_, _) => 100);
        WaterFixtures.Surface(perch, "wall", MapSurfaceRole.SupportFloor, WaterFixtures.Frame, 1280, 0, 1284, 2, (_, _) => 200);
        var beside = new MapSurfaceSet();
        WaterFixtures.Surface(beside, "perch", MapSurfaceRole.SupportFloor, WaterFixtures.Frame, 66, 0, 70, 2, (_, _) => 100);
        MapSurfacePatch end = beside.Patches.Single().Value;
        end.Records.Add(new MapBoundaryChain("wall-edge", MapChainKind.SurfaceEdge, new("wall", 20, 0), Edge("wall", 1280)));
        perch.Patches.Add(end.Key, end);
        (document.Surfaces, document.BuildingIntent, document.Water, document.Foliage) = (perch, null, null, null);
        document.Placements = [Tree(1, "perch", 63.5f)];
        return MapScenesWindow.Create(63.25f, -.75f, 63.75f, -.25f);
    }

    /// <summary>Only the search around the tree finds both of these floors. One brings the patch of a wall and the other its lower chain, so no window holds the wall.</summary>
    static MapSceneScope Strip(MapDocument document)
    {
        new MapScenesFarPatch(document).StoreWallBehind("stage", 5);
        document.Placements.Add(Tree(++document.NumericIdHighWaterMark, "floor", 3.5f));
        return MapScenesWindow.Create(40, 40, 42, 42) with { DrawBounds = new(-4, -64, -4, 4, 64, 4), Channels = MapSceneChannels.Placements };
    }

    static MapPlacement Tree(long id, string floor, float x) => new()
    {
        Id = "tree-1", Kind = "tree", AssetId = "tree", NumericId = id, X = x, Z = -.5f, Scale = 1,
        SupportBinding = new(MapSupportBindingKind.Surface, floor, null, null, null, null),
    };

    /// <summary>Two buildings paint the same floor. Its patch between them names another floor, and the window takes in both buildings and no ground between them.</summary>
    static MapSceneScope Paints(MapDocument document)
    {
        // Two slots, because a cell of this floor is four metres wide.
        const int apart = 512;
        MapSurfaceSet set = document.Surfaces;
        MapPrefabInstance first = document.Prefabs!.Instances.Single(i => i.Id == "a");
        // The name of a marker stands once in a map.
        var entry = new MapPrefabChildKey(MapPrefabChildKind.Marker, "entry");
        document.Prefabs = new(1, 1, [.. document.Prefabs.Instances, first with
        {
            Id = "a-east", Transform = first.Transform with { Position = first.Transform.Position + new System.Numerics.Vector3(apart, 0, 0) },
            Overrides = [.. first.Overrides, new MapPrefabRemoveOverride(entry)],
            Bindings = new(first.Bindings.Entries.Select(b => b with { WorldId = "a-east/" + b.Child.Key, NumericId = b.NumericId + 1000, Removed = b.Removed || b.Child == entry }).ToArray()),
        }], document.Prefabs.Transfers);
        document.NumericIdHighWaterMark += 1000;
        document.Bounds.MaxX = 1400;
        MapSurfacePatch Ground(long slot)
        {
            MapSurfacePatch patch = set.Patches[new(Painted, 0, 0)].Clone();
            patch.Key = new(Painted, slot, 0);
            MapTopologyRecord[] cells = [.. patch.Records.OfType<MapSpaceFootprint>().Select(f => f with { Id = f.Id + "-" + slot, Lattice = patch.Key })];
            patch.Records.Clear();
            patch.Records.AddRange(cells);
            set.Patches.Add(patch.Key, patch);
            return patch;
        }
        Ground(2);
        WaterFixtures.Surface(set, "third", MapSurfaceRole.SupportFloor, WaterFixtures.Frame, 1280, 0, 1284, 2, (_, _) => 200);
        MapSurfacePatch between = Ground(1);
        between.Records.Clear();
        between.Records.Add(new MapBoundaryChain("third-edge", MapChainKind.SurfaceEdge, new("third", 20, 0), Edge("third", 1280)));
        return MapScenesWindow.Create(1, -4, 4, -1) with { DrawBounds = new(-2, -64, -8, apart + 12, 64, 1), Channels = MapSceneChannels.Placements };
    }

    static MapChainVertex[] Edge(string surface, int x) => [.. new[] { x, x + 2 }.Select(c => new MapChainVertex(new(surface, MapLatticeAddress.Corner(c, 0)), null))];
    static MapStandaloneResourceTransform Pose(MapPrefabChildKind kind, string id, double x, double yaw, double scale) =>
        new(kind, id, new(x, 0, 0, yaw, scale), new string('a', 64));
}
