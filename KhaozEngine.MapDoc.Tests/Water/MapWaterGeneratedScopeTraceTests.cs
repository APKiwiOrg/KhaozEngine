using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Water;

public sealed class MapWaterGeneratedScopeTraceTests
{
    [Fact]
    public void Generated_scoped_water_keeps_fragment_payloads_and_exact_cell_owners()
    {
        var rows = new StringBuilder();
        var receipts = new StringBuilder();
        var bundles = new SortedDictionary<string, SortedDictionary<string, string>>(StringComparer.Ordinal);
        foreach (string name in new[] { "bodies-over-each-other", "turned-cave", "horizontal-opening",
                     "cell-over-a-patch-border", "portal", "point-contact", "hole", "equal-floor-openings" })
        {
            using var scenario = name switch
            {
                "point-contact" => MapWaterReferenceCases.SharedCornerOrHole(hole: false),
                "hole" => MapWaterReferenceCases.SharedCornerOrHole(hole: true),
                "equal-floor-openings" => MapWaterReferenceCases.EqualFloorOpenings(),
                _ => MapWaterReferenceCases.All[name](),
            };
            var admission = new MapSceneAdmission(new());
            using var peak = admission.ObservePeak();
            using var answer = scenario.Compile(admission: admission);
            Assert.Equal(MapSceneStatus.CompleteForScope, answer.Status);
            var result = Assert.IsType<MapScopedWaterResult>(answer.Water);
            Assert.NotEmpty(result.AcquiredCells);
            string packed = "packed-" + name;
            bundles.Add(packed, MapWaterNativeDependencyTraceTests.AssetBytes(scenario));
            Append(receipts, packed, "whole", "generated", admission.RetainedBytes, peak.WorkspaceBytes,
                WitnessDigest(result.AcquiredCellWitness), WitnessDigest(result.RequestedWitness), admission.PeakBytes,
                admission.PreparedFaces);
            Row("scope", packed, "whole", "generated", scenario.MinX, scenario.MinZ, scenario.MaxX,
                scenario.MaxZ, scenario.Padding, scenario.CellMetres, new MapWaterCompileLimits().MaxPairChecks,
                result.Status, result.Capacity?.LimitName ?? "-", result.Capacity?.Requested ?? 0,
                result.Capacity?.Allowance ?? 0, result.CandidateCells, result.PairChecks,
                result.AcquiredCellWitness.ScopeDigest, result.AcquiredCells.Count, result.Cells.Count,
                MapWaterNativeDependencyTraceTests.DocumentText(scenario));
            var visible = result.Cells.Select(c => MapWaterScopedCompiler.CellId(c.Key)).ToHashSet(StringComparer.Ordinal);
            foreach (var cell in result.AcquiredCells)
            {
                string id = MapWaterScopedCompiler.CellId(cell.Key);
                var key = cell.Key;
                Row("cell", key.BodyId, key.SpaceId, key.FragmentId.Length == 0 ? "-" : key.FragmentId,
                    key.StorageOwner.X, key.StorageOwner.Z, key.X, key.Z, id, cell.PayloadDigest,
                    BitConverter.SingleToInt32Bits(cell.SurfaceY).ToString("x8", CultureInfo.InvariantCulture),
                    cell.Medium.Key, cell.RenderMaterial, cell.Regions.Sum(r => r.Triangles.Count),
                    visible.Contains(id) ? 1 : 0);
            }
        }

        Check("water-scoped-generated.tsv", rows.ToString());
        Check("water-scoped-generated-receipts.tsv", receipts.ToString());
        Check("water-scoped-files.json", JsonSerializer.Serialize(bundles) + "\n");
        using var lost = MapWaterReferenceCases.All["first-refusal-in-cell-order"]();
        using var refused = lost.Compile();
        Assert.Equal(MapSceneStatus.Incomplete, refused.Status);
        Assert.IsType<MapScopedWaterResult>(refused.Water);
        string root = Assert.Single(lost.World.StorageDirectories);
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (string path in Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories))
            files.Add(Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/'),
                Convert.ToHexString(File.ReadAllBytes(path)).ToLowerInvariant());
        var lostInputs = new SortedDictionary<string, SortedDictionary<string, string>>(StringComparer.Ordinal)
        {
            ["files"] = files,
            ["packed-missing-dependency"] = MapWaterNativeDependencyTraceTests.AssetBytes(lost),
        };
        Check("water-scoped-missing-dependency.json", JsonSerializer.Serialize(lostInputs) + "\n");

        void Row(params object[] values) => Append(rows, values);
    }

    static void Append(StringBuilder rows, params object[] values) => rows.AppendJoin('\t',
        values.Select(value => Convert.ToString(value, CultureInfo.InvariantCulture))).Append('\n');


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

    static void Check(string file, string text)
    {
        if (Environment.GetEnvironmentVariable("KE_WATER_SCOPE_OUTPUT") is { } output)
            File.WriteAllText(Path.Combine(output, file), text);
        else
            Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", file)).ReplaceLineEndings("\n"), text);
    }
}
