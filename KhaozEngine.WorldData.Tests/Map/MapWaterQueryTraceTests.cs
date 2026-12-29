using System;
using System.Globalization;
using System.IO;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed partial class MapSceneAcquisitionTraceTests
{
    [Fact]
    public void Water_samples_keep_authored_precedence_and_exact_occupied_boundary_facts()
    {
        var rows = new StringBuilder();
        var receipts = new StringBuilder();
        foreach (string name in new[] { "river", "stacked" })
        {
            string folder = Path.Combine(MapScenesStorage.Fixtures, name);
            var document = MapDocumentFile.Load(Path.Combine(folder, "whole.json"));
            var assets = MapScenesStorage.ReadAssets(folder, document);
            foreach (string storage in new[] { "whole", "tiled" })
            {
                using var map = Open(folder, document, storage);
                var ready = Assert.IsType<MapSceneSource>(MapSceneSource.Capture(map, assets).Source);
                var scene = Assert.IsType<MapScopedScene>(ready.Acquire(Scope(-2, -4, 13, 5)).Scene);
                try
                {
                    var water = Assert.IsType<MapWaterSet>(scene.Water);
                    Trace(name, storage, "original", scene, water, rows, receipts);
                    if (name != "river") continue;
                    var withoutMedia = water.Clone();
                    withoutMedia.Media.Clear();
                    Trace(name, storage, "legacy-no-medium", scene, withoutMedia, rows, receipts);
                    var overlapping = water.Clone();
                    overlapping.Bodies.Add(overlapping.Bodies[0] with { Id = "z-overlapping" });
                    Trace(name, storage, "ambiguous", scene, overlapping, rows, receipts);
                    var body = water.Bodies[0];
                    var invalid = body with { Id = "z-incomplete", Domain = body.Domain with { Rects = [], Rings = [] } };
                    overlapping.Bodies.Insert(0, invalid);
                    Trace(name, storage, "first-invalid", scene, overlapping, rows, receipts);
                    var indexed = water.Clone();
                    indexed.Bodies.Clear();
                    for (int i = 0; i < 12; i++)
                        indexed.Bodies.Add(body with
                        {
                            Id = "far-" + i.ToString(CultureInfo.InvariantCulture),
                            Domain = body.Domain with { Rects = [new(16 + i, 0, 17 + i, 1)], Rings = [] },
                        });
                    indexed.Bodies.Insert(6, invalid);
                    indexed.Bodies.Add(body);
                    Trace(name, storage, "indexed-first-invalid", scene, indexed, rows, receipts);
                }
                finally { scene.PreparationOwnership?.Dispose(); }
            }
        }
        Compare("water-query.tsv", rows);
        Compare("water-query-receipts.tsv", receipts);
    }

    static void Trace(string map, string storage, string label, MapScopedScene scene, MapWaterSet water, StringBuilder rows, StringBuilder receipts)
    {
        var admission = Assert.IsType<MapSceneAdmission>(scene.SurfaceView.Scope.SceneAdmission);
        long acquiredBytes = admission.RetainedBytes;
        MapWaterQuery read;
        using (admission.Enter())
        {
            using var peak = admission.ObservePeak();
            read = new MapWaterQuery(scene.SurfaceView, water);
            Row(receipts, map, storage, label, admission.RetainedBytes - acquiredBytes, peak.WorkspaceBytes, peak.Bytes - acquiredBytes);
        }
        Row(rows, "query", map, storage, label, read.WaterDigest);
        foreach (var (x, y, z) in new[] { (0, -1, 0), (0, 0, 0), (1, -1, 1), (4, -1, 4), (7, -2, 2), (7, 0, 2), (7, 1, 2), (7, 3, 2), (9, 0, 2), (7, -2, -2), (7, 0, -2), (7, 1, -2), (7, 3, -2) })
        {
            var point = new MapFramePoint(WorldFrame.Origin, new(x, y, z));
            Sample(rows, "point", x, y, z, read.Sample(point));
            var exact = new MapExactPoint(new(x, 1), new(y, 1), new(z, 1));
            Sample(rows, "exact", x, y, z, read.SampleExact(exact));
            var column = read.Column(point);
            Row(rows, "column", x, y, z, column.Count);
            foreach (var member in column) Sample(rows, "interval", x, y, z, member);
        }
    }

    static void Sample(StringBuilder rows, string kind, int x, int y, int z, MapWaterSample sample) =>
        Row(rows, kind, x, y, z, sample.Status, sample.BodyId ?? "-", sample.SpaceId ?? "-", sample.Medium ?? "-",
            FloatBits(sample.LowerY), FloatBits(sample.UpperY), FloatBits(sample.NominalSurfaceY),
            sample.UpperIsFreeSurface ? 1 : 0, sample.LowerBoundaryId ?? "-", sample.UpperBoundaryId ?? "-",
            sample.Fragment?.Id ?? "-", sample.Witness.ScopedDigest, sample.WaterDigest,
            sample.ExactPoint.HasValue ? 1 : 0, sample.Detail ?? "-");

    static string FloatBits(float value) => BitConverter.SingleToInt32Bits(value).ToString("x8", CultureInfo.InvariantCulture);
}
