using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;

namespace KhaozEngine.Tests.MapDoc.Scene;

internal static partial class NativeSceneFixtures
{
    internal static NativeSceneFixture PolicyChain()
    {
        var fixture = NativeSceneFixtures.Create("empty");
        var outside = new MapRecordRef("outside", new("floor-0", 0, 0));
        fixture.Document.BuildingIntent = new(1, [], [], [], []) { Storeys = [new(1, "storey", "Storey", null)] };
        for (int i = 0; i < 3; i++)
        {
            string floor = "floor-" + i, room = "room-" + i;
            var patch = new MapSurfacePatch
            {
                Key = new(floor, i * 2, 0), Width = 1, Depth = 1,
                Heights = new int[4], Cells = new MapSurfaceCell[1], Presence = [1],
            };
            if (i == 0) patch.Records.Add(new MapSpaceDoc("outside", MapSpaceKind.Exterior, null, null, [], [], [], []));
            patch.Records.Add(new MapSpaceDoc(room, MapSpaceKind.Room, outside, null, [], [], [], []));
            patch.Records.Add(new MapPrismDomain("prism-" + i, 1, new(room, patch.Key), outside, "", "storey",
                new(MapLatticeFrame.ImportedMetreCentimetre, [new MapWaterRect(i * 128, 0, i * 128 + 130, 1)], []), 0, 3));
            fixture.Document.Surfaces.Refs.Add(new(floor, MapLatticeFrame.ImportedMetreCentimetre,
                MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, new string('a', 64)));
            fixture.Document.Surfaces.Patches.Add(patch.Key, patch);
        }
        return fixture;
    }
}
