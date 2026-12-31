using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.Tests.MapDoc;

/// <summary>Rooms of the map itself, each on its own patch of ground, for roof groups whose rooms lie far apart.</summary>
internal static class FarRoomFixtures
{
    internal static MapPrefabReference World(MapPrefabChildKind kind, string id) => new(MapPrefabReferenceScope.World, kind, id);
    internal static MapPrefabReference Room(int slot) => World(MapPrefabChildKind.Record, "hall-" + slot);

    /// <summary>Adds one room of 2 by 2 metres in each of these slots along X, and gives a link over the roof that names all of them through one group.</summary>
    internal static MapBuildingIntent Add(MapDocument document, string roof, params int[] slots)
    {
        var digests = new Dictionary<MapPatchKey, string>();
        foreach (int slot in slots)
        {
            var key = new MapPatchKey("halls-floor", slot, 0);
            var patch = new MapSurfacePatch
            {
                Key = key, Width = 4, Depth = 4, Heights = new int[25],
                Cells = Enumerable.Repeat(new MapSurfaceCell(10, 0, default, 0, default, default), 16).ToArray(), Presence = [0xffff],
            };
            MapRecordRef yard = new("yard-" + slot, key), room = new(Room(slot).Id, key);
            patch.Records.Add(new MapSpaceDoc(yard.Id, MapSpaceKind.Exterior, null, null, [], [], [], []));
            patch.Records.Add(new MapSpaceFootprint(yard.Id + "-cells", yard, key, Enumerable.Range(0, 16).Select(cell => cell / 4 * 64 + cell % 4).ToArray(),
                new(MapBoundKind.SupportFloor, key.SurfaceId, null), new(MapBoundKind.OpenTop, null, null)));
            patch.Records.Add(new MapSpaceDoc(room.Id, MapSpaceKind.Room, yard, null, [], [], [], []));
            patch.Records.Add(new MapPrismDomain(room.Id + "-ring", 1, room, yard, "", "halls-storey",
                new(MapLatticeFrame.ImportedMetreCentimetre, [new(slot * 64 + 1, 1, slot * 64 + 3, 3)], []), 0, 3));
            document.Surfaces.Patches.Add(key, patch);
            digests.Add(key, MapSurfaceSemantics.PatchDigest(patch));
        }
        var floor = new MapSurfaceRef("halls-floor", MapLatticeFrame.ImportedMetreCentimetre, MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, "");
        document.Surfaces.Refs.Add(floor with { SemanticSha256 = MapSurfaceSemantics.SurfaceDigest(floor, digests) });
        var named = World(MapPrefabChildKind.Placement, roof);
        return new(1, [new("hall-roof", named, [], [World(MapPrefabChildKind.RoofGroup, "halls")], 3)], [new("halls", slots.Select(Room).ToArray())], [], [])
        { Roofs = [named], Storeys = [new(1, "halls-storey", "Halls", null)] };
    }
}
