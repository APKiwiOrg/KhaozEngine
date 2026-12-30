using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapWaterCellUnionTraceTests
{
    const string FileName = "water-cell-union.tsv";

    [Fact]
    public void Cell_union_keeps_canonical_triangles_when_interval_sort_keys_tie()
    {
        var rows = new StringBuilder();
        Add("diagonal", Rect(0, 0, 4, 4), 100, 16_777_216);
        Add("joined-rectangle", Rect(0, 0, 2, 4).Concat(Rect(2, 0, 4, 4)), 100, 16_777_216);
        Add("hole", Rect(0, 0, 4, 1).Concat(Rect(0, 1, 1, 3)).Concat(Rect(3, 1, 4, 3)).Concat(Rect(0, 3, 4, 4)),
            200, 16_777_216);
        Add("point-contact", Rect(0, 0, 2, 2).Concat(Rect(2, 2, 4, 4)), 100, 16_777_216);
        Add("sort-ties", Rect(0, 0, 4, 4).Concat(Rect(0, 0, 4, 2)).Concat(Rect(0, 0, 4, 4).Reverse()), 100, 16_777_216);
        Add("intersection-charge", Rect(0, 0, 4, 4), 100, 1);
        Add("vertex-preflight", Rect(0, 0, 4, 4), 5, 16_777_216);

        uint seed = 0x4c416d70;
        for (int i = 0; i < 12; i++)
        {
            var triangles = new List<MapExactTriangle>();
            for (int j = 0; j < 5; j++)
            {
                seed = unchecked(seed * 1664525u + 1013904223u);
                int x = (int)(seed >> 24) % 3;
                int width = 1 + (int)(seed >> 16) % 4;
                int height = 1 + (int)(seed >> 8) % 4;
                triangles.AddRange(Rect(x, 0, x + width, height));
            }
            if ((i & 1) != 0) triangles.Reverse();
            Add("tied-seed-" + i, triangles, 200, 16_777_216);
        }

        string actual = rows.ToString();
        if (Environment.GetEnvironmentVariable("KE_WATER_UNION_UPDATE") is { } output)
            File.WriteAllText(Path.Combine(output, FileName), actual);
        else
            Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", FileName)), actual);

        void Add(string name, IEnumerable<MapExactTriangle> source, int vertices, long limit)
        {
            var meter = new MapWaterWorkBudget(limit, compile: true);
            var admission = new MapSceneAdmission(new());
            var input = source.ToArray();
            rows.Append(name).Append('\t').Append(vertices).Append('\t').Append(limit).Append('\t')
                .AppendJoin('|', input.Select(t => Point(t.A) + ";" + Point(t.B) + ";" + Point(t.C))).Append('\t');
            try
            {
                var result = MapWaterCellGeometry.Union(input, 0f, meter, admission, vertices);
                string triangles = string.Join("|", result.Select(t => Point(t.A) + ";" + Point(t.B) + ";" + Point(t.C)));
                rows.Append(triangles.Length == 0 ? "-" : triangles);
            }
            catch (MapWaterCapacityException error)
            {
                rows.Append(error.Message).Append(',').Append(error.Finding.Budget ?? "-").Append(',')
                    .Append(error.Finding.ActualCount?.ToString() ?? "-").Append(',').Append(error.Finding.Limit?.ToString() ?? "-");
            }
            rows.Append('\t').Append(meter.Charged).Append('\n');
        }
    }

    static MapExactTriangle[] Rect(int x0, int z0, int x1, int z1)
    {
        var a = Vertex(x0, z0); var b = Vertex(x1, z0); var c = Vertex(x1, z1); var d = Vertex(x0, z1);
        return [new(a, c, b), new(a, d, c)];
    }

    static MapExactPoint Vertex(int x, int z) => new(new(x, 1), new(0, 1), new(z, 1));
    static string Point(MapExactPoint p) => $"{p.X},{p.Y},{p.Z}";
}
