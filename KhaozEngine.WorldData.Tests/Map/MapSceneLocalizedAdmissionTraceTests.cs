using System.Linq;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed partial class MapSceneAcquisitionTraceTests
{
    [Fact]
    public void Empty_slots_requested_under_moved_floors_count_toward_scene_admission()
    {
        var trace = new StringBuilder();
        var (_, cave, caveAssets, caveScope) = MapScenesBorders.Build(BorderCase.CaveFarOutByItsFloors);
        Record("border", nameof(BorderCase.CaveFarOutByItsFloors), cave, caveAssets, caveScope, 17,
            new("cave-top", 2097151, -1), new("cave-top", 2097152, -1));

        var shortRow = MapScenesRoomRow.Build(5, toTheWest: true, RowLead.Walls | RowLead.Stairs, posed: true);
        var longRow = MapScenesRoomRow.Build(12, toTheWest: true, RowLead.Walls | RowLead.Stairs, posed: true);
        var rowScope = MapScenesRoomRow.Window(toTheWest: true, floorsAlone: true);
        Record("rows", "EastEnd5ByItsFloors", shortRow.Document, shortRow.Assets, rowScope, 11,
            new MapPatchKey(MapScenesRoomRow.Top, -943, -1));
        Record("rows", "EastEnd12ByItsFloors", longRow.Document, longRow.Assets, rowScope, 11,
            new MapPatchKey(MapScenesRoomRow.Top, -943, -1));
        Compare("scene-windows-localized-admission.tsv", trace);

        void Record(string fixture, string name, MapDocument document, MapAssetClosure assets, MapSceneScope scope,
            int exact, params MapPatchKey[] empty)
        {
            using var source = MapDocumentSource.FromDocument(document);
            foreach (int limit in new[] { exact - 1, exact })
            {
                var limits = new MapSceneLimits(MaxSelectedResources: limit);
                var scene = Assert.IsType<MapSceneSource>(MapSceneSource.Capture(source, assets, limits).Source);
                var admission = new MapSceneAdmission(limits);
                var result = MapSceneAcquisition.Run(scene, scope, admission);
                using var retained = result.Scene?.PreparationOwnership;
                if (limit < exact)
                {
                    Assert.Equal(MapSceneStatus.CapacityExceeded, result.Status);
                    Assert.Equal(new MapSceneCapacity(nameof(MapSceneLimits.MaxSelectedResources), exact, limit), result.Capacity);
                    continue;
                }

                Assert.Equal(MapSceneStatus.CompleteForScope, result.Status);
                var opened = Assert.IsType<MapScopedScene>(result.Scene);
                Assert.Equal(exact, admission.AdmittedResources.Count);
                foreach (var key in empty)
                {
                    Assert.Contains(admission.AdmittedResources, admitted => admitted == MapSceneAcquisition.PatchKey(key));
                    Assert.Contains(opened.SurfaceView.FactsForTests.Reads, read =>
                        read.Key == key && read.Status == MapPatchStatus.KnownEmpty && read.Patch is null);
                }
                Row(trace, fixture, name, admission.AdmittedResources.Count,
                    string.Join(',', empty.Select(key => MapSceneAcquisition.PatchKey(key).Id)));
            }
        }
    }
}
