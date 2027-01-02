using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.MapDoc.Water;

namespace KhaozEngine.Tests.WorldData.MapScenes;

/// <summary>What leads from one room to the next beside the portals. A wall shares a chain with the next one, and stairs share a portal. The parent of a room is its western neighbour.</summary>
[Flags]
public enum RowLead { None, Walls = 1, Stairs = 2, Parents = 4 }

/// <summary>A long cave of rooms in a row, each 64 metres long. Every record that one room could lead to the next by is there. The ceiling of a room also stores
/// the next room, portals and parents lead from room to room, and each ceiling reaches over the next floor, because its cells are a little longer.</summary>
internal static class MapScenesRoomRow
{
    internal const string Floor = "row-floor", Top = "row-top";
    /// <summary>The slots where a row begins that goes on to the east, and where one ends that goes on to the west. With poses the floors are stored so many slots further east, and the ceilings further west.</summary>
    const int West = 8, East = 58, FarOut = 1000;

    internal static (MapDocument Document, MapAssetClosure Assets) Build(int rooms, bool toTheWest, RowLead lead, bool posed)
    {
        var (document, assets, _) = MapScenesBuilder.Build("shore");
        MapSurfaceSet set = document.Surfaces;
        int first = toTheWest ? East - rooms : West, end = first + rooms, away = posed ? FarOut : 0;
        WaterFixtures.Surface(set, Floor, MapSurfaceRole.SupportFloor, WaterFixtures.Frame, (first + away) * 64, 0, (end + away) * 64, 1, (_, _) => 0);
        WaterFixtures.Surface(set, Top, MapSurfaceRole.Ceiling, WaterFixtures.Frame with { CellUnitMetres = new(65, 64) }, (first - away) * 64, 0, (end - away) * 64, 1, (_, _) => 300);
        for (int slot = first; slot < end; slot++)
        {
            MapSurfacePatch floor = set.Patches[new(Floor, slot + away, 0)], top = set.Patches[Of("", slot).Anchor];
            bool more = slot + 1 < end;
            MapBoundaryRef[] portals = [.. Between(slot, 1).Select(s => new MapBoundaryRef(Of("gate", s), s == slot ? MapSide.Front : MapSide.Back))];
            MapRecordRef[] stairs = lead.HasFlag(RowLead.Stairs) ? [.. Between(slot, 2).Select(s => Of("stairs", s))] : [];
            set.Patches[Hall(slot).Anchor].Records.Add(new MapSpaceDoc(Hall(slot).Id, MapSpaceKind.Cave, lead.HasFlag(RowLead.Parents) && slot > first ? Hall(slot - 1) : null, null, [], [], portals, stairs));
            floor.Records.Add(new MapSpaceFootprint($"hall-{slot}-cells", Hall(slot), floor.Key, [.. Enumerable.Range(0, 64)],
                new(MapBoundKind.SupportFloor, Floor, null), new(MapBoundKind.Ceiling, Top, null)));
            long x = (slot + away) * 64;
            MapScenesBuilder.AddRoom(top, Hall(more ? slot + 1 : slot), $"loft-{slot}", "lower-storey", new(x + 40, 0, x + 42, 1), 4, 6);
            if (!more) continue;
            MapLatticeVertex[] edge = [.. new[] { 0, 1 }.Select(z => new MapLatticeVertex(Floor, MapLatticeAddress.Corner(x + 64, z)))];
            top.Records.AddRange([new MapBoundaryChain($"sill-{slot}", MapChainKind.SurfaceEdge, new(Floor, slot + away + 1, 0), [.. edge.Select(v => new MapChainVertex(v, null))]),
                new MapBoundaryChain($"lintel-{slot}", MapChainKind.Authored, null, [.. edge.Select(v => new MapChainVertex(v, 300))]),
                new MapCavePortal($"gate-{slot}", Hall(slot), Hall(slot + 1), edge, Of("sill", slot), Of("lintel", slot))]);
            if (slot + 2 == end) continue;
            if (lead.HasFlag(RowLead.Walls)) top.Records.Add(new MapWallStrip($"wall-{slot}", Of("lintel", slot), Of("lintel", slot + 1), MapStripFacing.TwoSided, top.Cells[0].Underlay));
            if (lead.HasFlag(RowLead.Stairs)) top.Records.Add(new MapVerticalLink($"stairs-{slot}", Hall(slot), Hall(slot + 1), [], [Of("gate", slot), Of("gate", slot + 1)], []));
        }
        if (posed)
            document.NativeResourceTransforms = [Pose(MapPrefabChildKind.Surface, Floor, -64), Pose(MapPrefabChildKind.Surface, Top, 65),
                .. Enumerable.Range(first, rooms).Select(slot => Pose(MapPrefabChildKind.Record, $"loft-{slot}-domain", -64))];
        MapScenesBuilder.Seal(document);
        return (document, assets);

        // What a slot shares with the one before it and the one after it, as long as so many slots follow in the row.
        IEnumerable<int> Between(int slot, int follow) => new[] { slot - 1, slot }.Where(s => s >= first && s + follow < end);
        MapRecordRef Of(string kind, int slot) => new($"{kind}-{slot}", new(Top, slot - away, 0));
        MapRecordRef Hall(int slot) => Of("hall", slot > first ? slot - 1 : slot) with { Id = $"hall-{slot}" };
        static MapStandaloneResourceTransform Pose(MapPrefabChildKind kind, string id, int metres) => new(kind, id, new(metres * FarOut, 0, 0, 0, 1), new string('a', 64));
    }

    /// <summary>A window of half a metre at the end that the rows of all lengths have in common.</summary>
    internal static MapSceneScope Window(bool toTheWest, bool floorsAlone)
    {
        float x = toTheWest ? East * 64 - 1.5f : West * 64 + 1;
        MapSceneScope window = MapScenesWindow.Create(x, -.75f, x + .5f, -.25f);
        return floorsAlone ? window with { Surfaces = window.Surfaces with { Roles = [MapSurfaceRole.SupportFloor] } } : window;
    }
}
