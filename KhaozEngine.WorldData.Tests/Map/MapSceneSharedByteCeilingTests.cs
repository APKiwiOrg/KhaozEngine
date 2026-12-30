using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed partial class MapSceneAcquisitionTraceTests
{
    [Theory]
    [InlineData("cave")]
    [InlineData("river")]
    [InlineData("rooms")]
    [InlineData("shore")]
    [InlineData("stacked")]
    [InlineData("yard")]
    public void Scene_windows_record_the_managed_peak_of_accepted_acquisitions(string name)
    {
        string folder = Path.Combine(MapScenesStorage.Fixtures, name);
        var document = MapDocumentFile.Load(Path.Combine(folder, "whole.json"));
        var assets = MapScenesStorage.ReadAssets(folder, document);
        var rows = new StringBuilder();
        foreach (string storage in new[] { "whole", "tiled", "tiled-resident" })
        {
            using var map = Open(folder, document, storage);
            var source = Assert.IsType<MapSceneSource>(MapSceneSource.Capture(map, assets).Source);
            foreach (var (label, scope) in Windows(name, document, map.Tiles.TileSize, storage))
            {
                var admission = new MapSceneAdmission(source.Data.Limits);
                var result = MapSceneAcquisition.Run(source, scope, admission);
                if (result.Scene is null) continue;
                try
                {
                    Assert.True(admission.PeakBytes >= admission.RetainedBytes);
                    Row(rows, storage, label, result.Status, admission.PeakBytes, Population(result.Scene));
                }
                finally { result.Scene.PreparationOwnership?.Dispose(); }
            }
        }
        Compare("scene-shared-bytes-" + name + ".tsv", rows);
    }

    static string Population(MapScopedScene scene)
    {
        var surfaces = scene.SurfacesForTests;
        var product = scene.Product;
        var intent = scene.CapturedBuildingIntent;
        var records = surfaces.AllRecords().ToArray();
        var water = product.CapturedWater;
        var foliage = scene.CapturedFoliage;
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal)
        {
            ["Surfaces"] = surfaces.Refs.Count,
            ["Patches"] = surfaces.Patches.Count,
            ["ReadRows"] = scene.SurfaceView.FactsForTests.Reads.Count(),
            ["CornerDependencies"] = surfaces.Patches.Values.Sum(p => p.CornerDependencies.Count),
            ["EdgeSubdivisions"] = surfaces.Patches.Values.Sum(p => p.EdgeSubdivisions.Count),
            ["FootprintCells"] = records.OfType<MapSpaceFootprint>().Sum(r => r.SlotCells.Count),
            ["OpeningCells"] = records.OfType<MapHorizontalOpening>().Sum(r => r.SlotCells.Count),
            ["IndoorTags"] = surfaces.Refs.Sum(r => r.IndoorSpan?.DomainTags.Count ?? 0),
            ["Transforms"] = scene.Transforms.Count,
            ["Placements"] = scene.Placements.Count,
            ["PlacementTags"] = scene.Placements.Sum(p => p.Tags.Count),
            ["Markers"] = intent.Markers.Count,
            ["MarkerSupports"] = product.MarkerSupports.Count,
            ["Lights"] = intent.Lights.Count,
            ["Roofs"] = intent.Roofs.Count,
            ["RoofLinks"] = intent.RoofLinks.Count,
            ["RoofGroups"] = intent.RoofGroups.Count,
            ["Storeys"] = intent.Storeys.Count,
            ["WaterBodies"] = water?.Bodies.Count ?? 0,
            ["WaterRects"] = water?.Bodies.Sum(b => b.Domain.Rects.Count) ?? 0,
            ["WaterRings"] = water?.Bodies.Sum(b => b.Domain.Rings.Count) ?? 0,
            ["WaterCorners"] = product.WaterCorners.Values.Sum(r => r.Count),
            ["PaintRegions"] = product.PaintRegions.Values.Sum(p => p.Regions.Count),
            ["FoliageLayers"] = foliage?.Layers.Count ?? 0,
            ["FoliageChunks"] = foliage?.Layers.Sum(l => l.Chunks.Count) ?? 0,
        };
        foreach (var kind in records.GroupBy(r => r.GetType().Name, StringComparer.Ordinal))
            counts.Add(kind.Key, kind.Count());
        return string.Join(',', counts.Where(row => row.Value != 0)
            .Select(row => FormattableString.Invariant($"{row.Key}={row.Value}")).DefaultIfEmpty("-"));
    }

}
