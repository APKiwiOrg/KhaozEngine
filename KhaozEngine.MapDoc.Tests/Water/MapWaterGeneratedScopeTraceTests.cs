using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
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
        var bundles = new SortedDictionary<string, SortedDictionary<string, string>>(StringComparer.Ordinal);
        foreach (string name in new[] { "bodies-over-each-other", "turned-cave", "horizontal-opening",
                     "cell-over-a-patch-border", "portal", "point-contact", "hole" })
        {
            using var scenario = name switch
            {
                "point-contact" => MapWaterReferenceCases.SharedCornerOrHole(hole: false),
                "hole" => MapWaterReferenceCases.SharedCornerOrHole(hole: true),
                _ => MapWaterReferenceCases.All[name](),
            };
            using var answer = scenario.Compile();
            Assert.Equal(MapSceneStatus.CompleteForScope, answer.Status);
            var result = Assert.IsType<MapScopedWaterResult>(answer.Water);
            Assert.NotEmpty(result.AcquiredCells);
            string packed = "packed-" + name;
            bundles.Add(packed, MapWaterNativeDependencyTraceTests.AssetBytes(scenario));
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
        Check("water-scoped-files.json", JsonSerializer.Serialize(bundles) + "\n");

        void Row(params object[] values) => rows.AppendJoin('\t',
            values.Select(value => Convert.ToString(value, CultureInfo.InvariantCulture))).Append('\n');
    }

    static void Check(string file, string text)
    {
        if (Environment.GetEnvironmentVariable("KE_WATER_SCOPE_OUTPUT") is { } output)
            File.WriteAllText(Path.Combine(output, file), text);
        else
            Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", file)).ReplaceLineEndings("\n"), text);
    }
}
