using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.MapDoc.Prefabs;

namespace KhaozEngine.Tests.WorldData.MapScenes;

/// <summary>The tower of the yard with walls and stairs, turned, scaled and lifted as it stands there. Two other floors of it, twenty and forty metres beside it, store them,
/// so a window over the tower finds them by their own shape and not with the patch that it lies over. One wall leans, which no compiler takes.</summary>
internal static class MapScenesWalledTower
{
    internal const string Wall = "wall", Borrowed = "wall-on-lines-of-the-map", Slope = "slope", StairsAlongTheWall = "stairs-along-the-wall", StairsAlongARing = "stairs-along-a-ring", StairsWithoutAWall = "stairs-without-a-wall";
    internal const string Store = "store", Stairwell = "stairwell";
    /// <summary>A patch of the map that lies beside all windows and stores the lines of the borrowed wall. They run over the yard, through the middle of the tower.</summary>
    static readonly MapPatchKey Cave = new("cave-floor", 0, 0);

    /// <summary>The records of a building stay its own until it is unpacked. Then they are records of the map, and their floors keep the pose.</summary>
    internal static (MapDocument Document, MapAssetClosure Assets) Build(bool unpacked, Func<MapAssetClosure, IEnumerable<MapPrefabChild>>? more = null)
    {
        var (document, assets, _) = MapScenesBuilder.Build("yard");
        document.Surfaces.Patches[Cave].Records.AddRange(new[] { ("eaves-low", -600), ("eaves-high", -300) }.Select(line => new MapBoundaryChain(line.Item1, MapChainKind.Authored, null,
            [.. new[] { 88, 120 }.Select(x => new MapChainVertex(new("exterior", MapLatticeAddress.Create(x, 25, 16)), line.Item2))])));
        MapPrefabChild[] added = [.. Children(), .. more?.Invoke(assets) ?? []];
        foreach (MapPrefabChild child in added)
            Set(assets.GetPrefab("tower").Children.Any(c => c.Key == child.Key) ? new MapPrefabReplaceOverride(child.Key, child) : new MapPrefabAddOverride(child.Key, child));
        foreach (string room in new[] { "room", "upper-room" })
        {
            var child = (MapPrefabRecordChild)assets.GetPrefab("tower").Children.Single(c => c.Key == new MapPrefabChildKey(MapPrefabChildKind.Record, room));
            MapRecordRef[] links = [.. added.OfType<MapPrefabRecordChild>().Where(c => c.Value is MapVerticalLink).Select(c => new MapRecordRef(c.Key.Key, c.Anchor)).OrderBy(l => l.Id, StringComparer.Ordinal)];
            Set(new MapPrefabReplaceOverride(child.Key, child with
            {
                Value = (MapSpaceDoc)child.Value with { Links = links },
                References = PrefabFixtures.Slots([.. child.References, .. links.Select((l, i) => PrefabFixtures.Ref($"/value/links/{i}", l.Id, l.Anchor.SurfaceId))]),
            }));
        }
        if (unpacked) Edit(new MapUnpackPrefab("tower"));
        MapScenesBuilder.Seal(document);
        return (document, assets);

        void Set(MapPrefabOverride change) => Edit(new MapSetPrefabOverride("tower", change));
        void Edit(MapPrefabEdit edit) => document = MapPrefabEdits.Prepare(document, assets, edit).After;
    }

    /// <summary>A window of half a metre in the middle of the tower, and one of a metre beside all that stands there.</summary>
    internal static MapSceneScope Middle { get; } = MapScenesWindow.Create(25.25f, -6.5f, 25.75f, -6);
    internal static MapSceneScope Beside { get; } = MapScenesWindow.Create(32, -3, 33, -2);

    static IEnumerable<MapPrefabChild> Children()
    {
        MapSurfacePatch store = PrefabFixtures.Patch(Store, 1, 1, 0);
        store.CellMinX = 20;
        yield return PrefabFixtures.SurfaceChild(Store, MapSurfaceRole.SupportFloor, store);
        foreach (MapPrefabChild child in Strip(Wall, Here, (0, 2), (4, 2))) yield return child;
        foreach (MapPrefabChild child in Strip(Slope, Here, (0, 0), (4, 0), lean: 4)) yield return child;
        yield return Child(Here, new MapWallStrip(Borrowed, new("eaves-low", Cave), new("eaves-high", Cave), MapStripFacing.TwoSided, 1),
            PrefabFixtures.Ref("/value/lowerChain", "eaves-low", Cave.SurfaceId, MapPrefabReferenceScope.World), PrefabFixtures.Ref("/value/upperChain", "eaves-high", Cave.SurfaceId, MapPrefabReferenceScope.World));
        yield return Line("back-bottom", Here, "floor", 0, (0, 4), (4, 4));
        yield return Line("back-top", Here, "ceiling", 300, (0, 4), (4, 4));
        yield return Child(Here, new MapCavePortal("back-gate", new("room", new("floor", 0, 0)), new("$parent", new("$parent", 0, 0)), [At("floor", 0, 4), At("floor", 4, 4)], Own("back-bottom"), Own("back-top")),
            PrefabFixtures.Ref("/value/fromSpace", "room", "floor"), PrefabFixtures.Ref("/value/toSpace", "$parent", "$parent"), PrefabFixtures.Surf("/value/interval/0/surfaceId", "floor"),
            PrefabFixtures.Surf("/value/interval/1/surfaceId", "floor"), PrefabFixtures.Ref("/value/bandBottom", "back-bottom", Store), PrefabFixtures.Ref("/value/bandTop", "back-top", Store));
        yield return Link(StairsAlongTheWall, Here, "geometryOwners", Own(Wall));
        MapSurfacePatch stairwell = PrefabFixtures.Patch(Stairwell, 1, 1, 0);
        stairwell.CellMinX = 40;
        yield return PrefabFixtures.SurfaceChild(Stairwell, MapSurfaceRole.SupportFloor, stairwell);
        yield return Link(StairsAlongARing, stairwell.Key, "geometryOwners", new MapRecordRef("room-domain", new("floor", 0, 0)));
        yield return Link(StairsWithoutAWall, Here, "portals", Own("back-gate"), new("room-portal", new("floor", 0, 0)));
    }

    /// <summary>A wall of the tower, which leans when its upper chain lies further along z.</summary>
    internal static IEnumerable<MapPrefabChild> Strip(string id, MapPatchKey at, (int X, int Z) from, (int X, int Z) to, int lean = 0) =>
    [
        Line(id + "-low", at, "floor", 0, from, to), Line(id + "-high", at, "ceiling", 300, (from.X, from.Z + lean), (to.X, to.Z + lean)),
        Child(at, new MapWallStrip(id, new(id + "-low", at), new(id + "-high", at), MapStripFacing.TwoSided, 1),
            PrefabFixtures.Ref("/value/lowerChain", id + "-low", at.SurfaceId), PrefabFixtures.Ref("/value/upperChain", id + "-high", at.SurfaceId)),
    ];

    static MapPrefabRecordChild Line(string id, MapPatchKey at, string surface, int height, (int X, int Z) from, (int X, int Z) to) =>
        Child(at, new MapBoundaryChain(id, MapChainKind.Authored, null, [new(At(surface, from.X, from.Z), height), new(At(surface, to.X, to.Z), height)]),
            PrefabFixtures.Surf("/value/vertices/0/vertex/surfaceId", surface), PrefabFixtures.Surf("/value/vertices/1/vertex/surfaceId", surface));

    internal static MapPrefabRecordChild Link(string id, MapPatchKey at, string member, params MapRecordRef[] carriers)
    {
        var link = new MapVerticalLink(id, new("upper-room", new("upper-floor", 0, 0)), new("room", new("floor", 0, 0)), [], [], []);
        return Child(at, member == "portals" ? link with { Portals = carriers } : link with { GeometryOwners = carriers },
            [PrefabFixtures.Ref("/value/upperSpace", "upper-room", "upper-floor"), PrefabFixtures.Ref("/value/lowerSpace", "room", "floor"),
                .. carriers.Select((c, i) => PrefabFixtures.Ref($"/value/{member}/{i}", c.Id, c.Anchor.SurfaceId))]);
    }

    static MapPrefabRecordChild Child(MapPatchKey at, MapTopologyRecord record, params object[] references) =>
        new(new(MapPrefabChildKind.Record, record.Id), record, at) { References = PrefabFixtures.Slots([PrefabFixtures.Anchor(at.SurfaceId), .. references]) };

    static readonly MapPatchKey Here = new(Store, 0, 0);
    static MapRecordRef Own(string id) => new(id, Here);
    static MapLatticeVertex At(string surface, int x, int z) => new(surface, MapLatticeAddress.Corner(x, z));
}
