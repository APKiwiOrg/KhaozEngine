using System;
using System.Globalization;
using System.Text.Json;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Tests.WorldData.MapScenes;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed partial class MapSceneAcquisitionTraceTests
{
    [Fact]
    public void Scoped_water_acquires_canonical_cells_before_selecting_the_draw_window()
    {
        var rows = new StringBuilder();
        var receipts = new StringBuilder();
        foreach (string name in new[] { "cave", "river", "rooms", "shore", "stacked", "yard" })
        {
            string folder = Path.Combine(MapScenesStorage.Fixtures, name);
            var document = MapDocumentFile.Load(Path.Combine(folder, "whole.json"));
            var assets = MapScenesStorage.ReadAssets(folder, document);
            foreach (string storage in new[] { "whole", "tiled" })
            {
                using var source = Open(folder, document, storage);
                var ready = Assert.IsType<MapSceneSource>(MapSceneSource.Capture(source, assets).Source);
                var border = name == "yard" ? MapScenesWindow.MovedPool : MapScenesWindow.Border(name);
                Trace(name, storage, "border", ready, border, 2, new(), rows, receipts);
                Trace(name, storage, "padded", ready, border with { MotionPaddingMetres = .75 }, 2, new(), rows, receipts);
                Trace(name, storage, "limited", ready, border, 2, new(MaxPairChecks: 8), rows, receipts);
            }
        }
        Compare("water-scoped-cells.tsv", rows);
        Compare("water-scoped-receipts.tsv", receipts);
    }

    static void Trace(string map, string storage, string label, MapSceneSource source, MapSceneScope scope,
        float cellMetres, MapWaterCompileLimits limits, StringBuilder rows, StringBuilder receipts)
    {
        var acquired = source.Acquire(scope);
        var scene = Assert.IsType<MapScopedScene>(acquired.Scene);
        try
        {
            var admission = new MapSceneAdmission(scene.Source.Data.Limits);
            using var entered = admission.Enter();
            using var peak = admission.ObservePeak();
            using var result = MapWaterScopedCompiler.Compile(scene, cellMetres, limits);
            Row(receipts, map, storage, label, admission.RetainedBytes, peak.WorkspaceBytes,
                WitnessDigest(result.AcquiredCellWitness), WitnessDigest(result.RequestedWitness), admission.PeakBytes,
                admission.PreparedFaces);
            var box = scope.DrawBounds;
            Row(rows, "scope", map, storage, label, box.MinX, box.MinZ, box.MaxX, box.MaxZ,
                scope.MotionPaddingMetres, cellMetres, limits.MaxPairChecks, result.Status,
                result.Capacity?.LimitName ?? "-", result.Capacity?.Requested ?? 0, result.Capacity?.Allowance ?? 0,
                result.CandidateCells, result.PairChecks, result.AcquiredCellWitness.ScopeDigest,
                result.AcquiredCells.Count, result.Cells.Count);
            var visible = result.Cells.Select(c => MapWaterScopedCompiler.CellId(c.Key)).ToHashSet(StringComparer.Ordinal);
            foreach (var cell in result.AcquiredCells)
            {
                string id = MapWaterScopedCompiler.CellId(cell.Key);
                var key = cell.Key;
                Row(rows, "cell", key.BodyId, key.SpaceId, key.FragmentId.Length == 0 ? "-" : key.FragmentId,
                    key.StorageOwner.X, key.StorageOwner.Z, key.X, key.Z, id, cell.PayloadDigest,
                    BitConverter.SingleToInt32Bits(cell.SurfaceY).ToString("x8", CultureInfo.InvariantCulture),
                    cell.Medium.Key, cell.RenderMaterial, cell.Regions.Sum(r => r.Triangles.Count),
                    visible.Contains(id) ? 1 : 0);
            }
        }
        finally { scene.PreparationOwnership?.Dispose(); }
    }

    [Fact]
    public void Generated_scoped_water_receipts_count_prepared_faces()
    {
        var receipts = new StringBuilder();
        foreach (var line in File.ReadLines(MapPageTrace.Fixture("water-scoped-generated.tsv")))
        {
            if (!line.StartsWith("scope\t", StringComparison.Ordinal)) continue;
            var row = line.Split('\t', 21);
            float Number(int at) => float.Parse(row[at], CultureInfo.InvariantCulture);
            var (document, assets) = PackedWater(row[1], row[20]);
            using var source = MapDocumentSource.FromDocument(document);
            var ready = Assert.IsType<MapSceneSource>(MapSceneSource.Capture(source, assets).Source);
            var scope = new MapSceneScope(
                new(WorldFrame.Origin, new(Number(4), Number(5)), new(Number(6), Number(7)), null, null,
                    Enum.GetValues<MapSurfaceRole>(), null, new()),
                new(Number(4), -100, Number(5), Number(6), 100, Number(7)), MapSceneChannels.Water, Number(8));
            var scene = Assert.IsType<MapScopedScene>(ready.Acquire(scope).Scene);
            try
            {
                var admission = new MapSceneAdmission(scene.Source.Data.Limits);
                using var entered = admission.Enter();
                using var peak = admission.ObservePeak();
                using var result = MapWaterScopedCompiler.Compile(scene, Number(9),
                    new(MaxPairChecks: int.Parse(row[10], CultureInfo.InvariantCulture)));
                Row(receipts, row[1], row[2], row[3], admission.RetainedBytes, peak.WorkspaceBytes,
                    WitnessDigest(result.AcquiredCellWitness), WitnessDigest(result.RequestedWitness), admission.PeakBytes,
                    admission.PreparedFaces);
            }
            finally { scene.PreparationOwnership?.Dispose(); }
        }
        Compare("water-scoped-generated-receipts.tsv", receipts);
    }

    static (MapDocument Document, MapAssetClosure Assets) PackedWater(string name, string json)
    {
        var document = MapDocumentFile.LoadText(json);
        using var payloads = JsonDocument.Parse(File.ReadAllText(MapPageTrace.Fixture("water-scoped-files.json")));
        var files = payloads.RootElement.GetProperty(name).EnumerateObject().ToDictionary(
            row => row.Name, row => new MapAssetGraphFile("bytes", Convert.FromHexString(row.Value.GetString()!)),
            StringComparer.Ordinal);
        return (document, MapAssetClosure.Load(document.NativeAssets, new MapAssetGraphSource(files)));
    }

    static string WitnessDigest(MapSceneWitness witness) => MapCanonical.HashHex(writer =>
    {
        writer.WriteStartArray();
        writer.WriteBooleanValue(witness.CompleteForScope);
        writer.WriteBooleanValue(witness.WholeWorldComplete);
        foreach (var rows in new[] { witness.Required, witness.Present, witness.KnownEmpty, witness.Unavailable })
        {
            writer.WriteStartArray();
            foreach (var row in rows)
            {
                writer.WriteStringValue(row.Kind);
                writer.WriteStringValue(row.Id);
            }
            writer.WriteEndArray();
        }
        writer.WriteEndArray();
    });
}
