using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed partial class MapSceneAcquisitionTraceTests
{
    [Fact]
    public void Scoped_water_acquires_canonical_cells_before_selecting_the_draw_window()
    {
        var rows = new StringBuilder();
        var receipts = new StringBuilder();
        foreach (string name in new[] { "cave", "river", "rooms", "shore", "stacked" })
        {
            string folder = Path.Combine(MapScenesStorage.Fixtures, name);
            var document = MapDocumentFile.Load(Path.Combine(folder, "whole.json"));
            var assets = MapScenesStorage.ReadAssets(folder, document);
            foreach (string storage in new[] { "whole", "tiled" })
            {
                using var source = Open(folder, document, storage);
                var ready = Assert.IsType<MapSceneSource>(MapSceneSource.Capture(source, assets).Source);
                var border = MapScenesWindow.Border(name);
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
                WitnessDigest(result.AcquiredCellWitness), WitnessDigest(result.RequestedWitness), admission.PeakBytes);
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
