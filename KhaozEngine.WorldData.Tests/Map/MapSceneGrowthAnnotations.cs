using System.Linq;
using System.Numerics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Markers;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed partial class MapSceneAcquisitionTraceTests
{
    static void PopulateGrowthAnnotations(MapDocument document, string kind, int count)
    {
        var ids = Enumerable.Range(0, count);
        if (kind == "lights")
        {
            document.BuildingIntent = new(1, [], [], ids.Select(i =>
                new MapLocalLightDoc(1, "light-" + i, null, new(2, 1, 1), Vector3.One, 1, 2, false)).ToArray(), []);
            return;
        }
        if (kind == "markers")
        {
            document.BuildingIntent = new(1, [], [], [], ids.Select(i =>
                new MapLocalMarkerDoc(2, "marker-" + i, "Marker " + i, new(2, 1, 1), 0, "Landmark", true, ["named"])
                { HeightMode = MapMarkerHeightMode.Explicit }).ToArray());
            return;
        }
        var patch = GrowthPatch("floor");
        var outside = new MapSpaceDoc("outside", MapSpaceKind.Exterior, null, null, [], [], [], []);
        patch.Records.Add(outside);
        if (kind == "water-bodies")
        {
            document.Water = new();
            document.Water.Media.Add(new("fresh", MapWaterMediumKind.Water, 1));
            document.Water.Bodies.AddRange(ids.Select(i => new MapWaterBodyDoc("body-" + i, 1, "fresh", "water-material",
                new(MapLatticeFrame.ImportedMetreCentimetre, [new(i, 0, i + 1, 1)], []), [new("outside", patch.Key)])));
        }
        else
        {
            var parent = new MapRecordRef("outside", patch.Key);
            patch.Records.Add(new MapSpaceDoc("room", MapSpaceKind.Room, parent, null, [], [], [], []));
            patch.Records.Add(new MapPrismDomain("prism", 1, new("room", patch.Key), parent, "", "storey",
                new(MapLatticeFrame.ImportedMetreCentimetre, [new(0, 0, 1, 1)], []), 0, 2));
            var room = new MapPrefabReference(MapPrefabReferenceScope.World, MapPrefabChildKind.Record, "room");
            var roof = new MapPrefabReference(MapPrefabReferenceScope.World, MapPrefabChildKind.Placement, "roof");
            document.Placements.Add(GrowthPlacement(roof.Id, 0));
            var groups = ids.Select(i => new MapRoofGroupDoc("group-" + i, [room])).ToArray();
            document.BuildingIntent = kind == "roof-links"
                ? new(1, ids.Select(i => new MapRoofLinkDoc("link-" + i, roof, [room], [], 2)).ToArray(), [], [], []) { Roofs = [roof] }
                : new(1, [], groups, [], []) { Roofs = [roof] };
            document.BuildingIntent = new(1, document.BuildingIntent.RoofLinks, document.BuildingIntent.RoofGroups, [], [])
            {
                Roofs = [roof],
                Storeys = [new(1, "storey", "Storey", null)],
            };
        }
        document.Surfaces.Refs.Add(GrowthSurface("floor", [patch]));
        document.Surfaces.Patches.Add(patch.Key, patch);
    }
}
