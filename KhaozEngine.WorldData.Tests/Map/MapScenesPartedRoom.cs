using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.MapDoc.Water;

namespace KhaozEngine.Tests.WorldData.MapScenes;

/// <summary>The shore with a ceiling 1280 metres to the east, whose patch can take the ring of the room away from it.</summary>
internal static class MapScenesPartedRoom
{
    internal const string Room = "shore-room", Ring = "shore-room-domain";
    internal static readonly MapPatchKey Floor = new("floor", 0, 0), Upper = new("upper", 0, 0), Far = new("far", 20, 0);
    internal static readonly MapRecordAnchorMove RoomUp = new(Room, Floor, Upper), RingAway = new(Ring, Floor, Far);

    internal static MapSceneScope OverTheRoom { get; } = MapScenesWindow.Create(-1, -1, 2, 2);
    internal static MapSceneScope OverTheRing { get; } = MapScenesWindow.Create(1281, 0, 1283, 1);

    /// <summary>Stores the records where the moves say, which no edit does when that parts the room and its ring.</summary>
    internal static (MapDocument Document, MapAssetClosure Assets) Build(params MapRecordAnchorMove[] moves)
    {
        var (document, assets, _) = MapScenesBuilder.Build("shore");
        WaterFixtures.Surface(document.Surfaces, Far.SurfaceId, MapSurfaceRole.Ceiling, WaterFixtures.Frame, 1280, 0, 1284, 2, (_, _) => 500);
        MapScenesBuilder.Seal(document);
        foreach (MapRecordAnchorMove move in moves)
        {
            List<MapTopologyRecord> from = document.Surfaces.Patches[move.From].Records;
            MapTopologyRecord record = from.Single(r => r.Id == move.RecordId);
            from.Remove(record);
            document.Surfaces.Patches[move.To].Records.Add(record);
            if (move.RecordId != Room) continue;
            foreach (MapSurfacePatch patch in document.Surfaces.Patches.Values)
                if (patch.Records.FindIndex(r => r.Id == Ring) is >= 0 and var at) patch.Records[at] = (MapPrismDomain)patch.Records[at] with { Space = new(Room, move.To) };
        }
        return (document, assets);
    }
}
