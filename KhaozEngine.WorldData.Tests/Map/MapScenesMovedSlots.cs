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
using KhaozEngine.Tests.MapDoc.Water;

namespace KhaozEngine.Tests.WorldData.MapScenes;

public enum SlotCase
{
    StairsOnAFloor, WallOnAFloor, WallOverTheWindow, StairsToAKnownHouse, StairsOnAPaintedFloor,
    StairsOnACeiling, WallOnACeiling, StairsOnACeilingOverMovedGround, StairsOnACeilingOfABuilding, StairsOnACeilingOverCellsOfTheMap, StairsOnACeilingOverCellsOfAnotherBuilding,
}

/// <summary>Ground under a window, and another floor or ceiling whose patch fills the slot under the window with ground that lies beside it. One of the two is moved, or a building
/// names the other one. That patch stores stairs or a wall on lines of a house, and nothing else names the house.</summary>
internal static class MapScenesMovedSlots
{
    internal const string Wall = "wall", Stairs = "stairs";
    const int Side = MapPatchKey.SlotCells, West = 2 * Side;
    const long Yard = 20 * Side, House = 40 * Side, Ground = 60 * Side;
    internal static readonly MapSceneScope Window = MapScenesWindow.Create(West + .25f, -1.75f, West + 1.75f, -.25f);

    /// <summary>The map whose assets the case uses.</summary>
    internal static string Assets(SlotCase slot) => slot is SlotCase.StairsOnAPaintedFloor || Cellars(slot) ? "yard" : "shore";

    static bool Cellars(SlotCase slot) => slot is SlotCase.StairsOnACeilingOfABuilding or SlotCase.StairsOnACeilingOverCellsOfTheMap or SlotCase.StairsOnACeilingOverCellsOfAnotherBuilding;

    internal static (MapDocument Document, MapAssetClosure Assets) Build(SlotCase slot)
    {
        bool painted = slot == SlotCase.StairsOnAPaintedFloor, cellar = Cellars(slot), building = painted || cellar;
        MapDocument document;
        MapAssetClosure assets;
        if (building) (document, assets) = PrefabFixtures.Village();
        else (document, assets, _) = MapScenesBuilder.Build("shore");
        document.Foliage = null;
        MapSurfaceSet set = document.Surfaces;
        ushort material = set.Patches.Values.First(p => p.Key.SurfaceId == (building ? "exterior" : "floor")).Cells[0].Underlay;
        bool roof = cellar || slot is SlotCase.StairsOnACeiling or SlotCase.WallOnACeiling or SlotCase.StairsOnACeilingOverMovedGround;
        bool stairs = slot is not (SlotCase.WallOnAFloor or SlotCase.WallOverTheWindow or SlotCase.WallOnACeiling);
        bool over = slot == SlotCase.WallOverTheWindow, moved = slot == SlotCase.StairsOnACeilingOverMovedGround;

        MapSurfacePatch near = Patch("near", moved ? Ground : West, 4), house = Patch("house", House + (over ? 30 : 0), 6);
        MapSurfacePatch store = cellar ? Patch("vault", West - 30, 6, MapSurfaceRole.Ceiling, -6) : roof ? Patch("vault", (moved ? West : Yard + Side) + 24, 6, MapSurfaceRole.Ceiling) : Patch("yard", Yard + Side + 24, 6);
        MapSurfacePatch first = building ? store : roof ? near : Patch("yard", Yard + 40, 6);
        MapRecordRef outside = new("way-outside", first.Key), inside = new("way-inside", outside.Anchor), low = new("house-low", house.Key), high = new("house-high", house.Key);
        foreach (MapRecordRef space in new[] { outside, inside })
            set.Patches[space.Anchor].Records.Add(new MapSpaceDoc(space.Id, roof ? MapSpaceKind.Cave : MapSpaceKind.Exterior, null, null, [], [], [], stairs ? [new(Stairs, store.Key)] : []));
        // Only the building that stands on the ground under the window names the other floor or the ceiling there.
        MapRecordRef stands = building ? new("near-outside", near.Key) : outside;
        if (building) near.Records.Add(new MapSpaceDoc(stands.Id, MapSpaceKind.Exterior, null, null, [], [], [], []));
        near.Records.Add(new MapSpaceFootprint("near-cells", stands, near.Key, [0, 1, Side, Side + 1], new(MapBoundKind.SupportFloor, "near", null),
            roof && !cellar ? new(MapBoundKind.Ceiling, "vault", null) : new(MapBoundKind.OpenTop, null, null)));
        if (slot == SlotCase.StairsToAKnownHouse) near.Records.Add(Line("near-line", 100));
        house.Records.AddRange([Line(low.Id, 100), Line(high.Id, 300)]);
        store.Records.Add(stairs ? new MapVerticalLink(Stairs, outside, inside, [], [], [low]) : new MapWallStrip(Wall, low, high, MapStripFacing.TwoSided, material));

        // The turned cellar lies under these three. Only the box around it touches the slot of the one that stores the stairs.
        if (cellar) foreach (var (x, z) in new[] { (0, 0), (-6, 0), (0, -6) }) Patch("vault", West + x, 6, MapSurfaceRole.Ceiling, z);
        // The room is stored on a floor of its own building, and its cells can lie on a floor that somebody else has.
        var turned = new MapTransform(new(West + 1.9f, -3, .93f), MathF.PI / 4, 1);
        string? cells = slot switch { SlotCase.StairsOnACeilingOverCellsOfTheMap => "base", SlotCase.StairsOnACeilingOverCellsOfAnotherBuilding => "prefab/base-building/Surface/cellar-floor", _ => null };
        if (cells == "base")
        {
            Patch(cells, 0, 1);
            int at = set.Refs.FindIndex(s => s.Id == cells);
            set.Refs[at] = set.Refs[at] with { Frame = set.Refs[at].Frame with { CellUnitMetres = new(4, 1) } };
            document.NativeResourceTransforms = [Shift(cells, 0) with { Transform = MapEffectiveTransform.From(turned) }];
        }
        if (building)
        {
            MapScenesBuilder.Seal(document);
            if (cells is not (null or "base")) Place("base-building", turned, [Added(Floor(4))]);
            Place("near-building", cellar && cells is null ? turned : new(new(West, 1, 0), 0, 1), cellar ? Cellar(cells) : [Paint()]);
        }
        // Nothing else is moved over the cellar.
        if (!cellar) document.NativeResourceTransforms = [Shift("house", over ? West - House : West + 30 - House), moved ? Shift("near", West - Ground) : Shift(roof ? "vault" : "yard", West - Yard - Side)];
        MapScenesBuilder.Seal(document);
        return (document, assets);

        MapSurfacePatch Patch(string id, long x, int size, MapSurfaceRole role = MapSurfaceRole.SupportFloor, int z = 0)
        {
            var made = new MapSurfaceSet();
            WaterFixtures.Surface(made, id, role, WaterFixtures.Frame, x, z, x + size, z + size, (_, _) => role != MapSurfaceRole.Ceiling ? 0 : cellar ? -100 : 400);
            MapSurfacePatch patch = made.Patches.Values.Single();
            for (int c = 0; c < patch.Cells.Length; c++) patch.Cells[c] = patch.Cells[c] with { Underlay = material };
            if (!set.Refs.Exists(s => s.Id == id)) set.Refs.Add(made.Refs.Single());
            set.Patches.Add(patch.Key, patch);
            return patch;
        }
        void Place(string id, MapTransform at, IEnumerable<MapPrefabOverride> more) =>
            document = MapPrefabEdits.Prepare(document, assets, new MapPlacePrefab(id, "canopy", at) { ParentSpace = stands, InitialOverrides = [.. PrefabFixtures.MarkerNames(assets.GetPrefab("canopy"), id), .. more] }).After;
        // Paint for the yard beside the ground of the yard.
        static MapPrefabOverride Paint()
        {
            MapPrefabSurfaceChild paint = PrefabFixtures.SurfaceChild("paint", MapSurfaceRole.PaintOverride, PrefabFixtures.Patch("paint", 2, 2, 0));
            return new MapPrefabAddOverride(paint.Key, paint with
            {
                Surface = paint.Surface with { PaintTargetSurfaceId = "yard" },
                References = [.. paint.References, PrefabFixtures.Surf("/surface/paintTargetSurfaceId", "yard", MapPrefabReferenceScope.World)],
            });
        }
        static MapPrefabSurfaceChild Floor(int metres)
        {
            MapPrefabSurfaceChild floor = PrefabFixtures.SurfaceChild("cellar-floor", MapSurfaceRole.SupportFloor, PrefabFixtures.Patch("cellar-floor", 1, 1, 0));
            return floor with { Surface = floor.Surface with { Frame = floor.Surface.Frame with { CellUnitMetres = new(metres, 1) } } };
        }
        static MapPrefabOverride Added(MapPrefabChild child) => new MapPrefabAddOverride(child.Key, child);
        // A room that ends under the ceiling of the map, over a cell of four metres.
        static IEnumerable<MapPrefabOverride> Cellar(string? cells)
        {
            MapRecordRef space = new("cellar", new("cellar-floor", 0, 0));
            string own = space.Anchor.SurfaceId, floor = cells ?? own;
            MapPrefabReferenceScope scope = cells is null ? MapPrefabReferenceScope.Local : MapPrefabReferenceScope.World;
            MapPrefabReferenceSlot anchor = PrefabFixtures.Anchor(own);
            MapPrefabChild[] added =
            [
                Floor(cells is null ? 4 : 1),
                new MapPrefabRecordChild(new(MapPrefabChildKind.Record, space.Id), new MapSpaceDoc(space.Id, MapSpaceKind.Cave, null, null, [], [], [], []), space.Anchor)
                { References = [anchor] },
                new MapPrefabRecordChild(new(MapPrefabChildKind.Record, "cellar-cells"),
                    new MapSpaceFootprint("cellar-cells", space, new(floor, 0, 0), [0], new(MapBoundKind.SupportFloor, floor, null), new(MapBoundKind.Ceiling, "vault", null)), space.Anchor)
                {
                    References = PrefabFixtures.Slots(anchor, PrefabFixtures.Ref("/value/space", space.Id, own), PrefabFixtures.Surf("/value/lattice/surfaceId", floor, scope),
                        PrefabFixtures.Surf("/value/lower/surfaceId", floor, scope), PrefabFixtures.Surf("/value/upper/surfaceId", "vault", MapPrefabReferenceScope.World)),
                },
            ];
            return added.Select(Added);
        }
        static MapStandaloneResourceTransform Shift(string id, long east) => new(MapPrefabChildKind.Surface, id, new(east, 0, 0, 0, 1), new string('a', 64));
        static MapBoundaryChain Line(string id, int height) => new(id, MapChainKind.Authored, null,
            [.. new[] { 0, 2 }.Select(x => new MapChainVertex(new("house", MapLatticeAddress.Corner(House + x, 1)), height))]);
    }
}
