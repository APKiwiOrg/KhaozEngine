using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Water;

public sealed class MapWaterFootprintOverlapTests
{
    static MapWaterDomain Compile(params MapWaterRect[] rects) => MapWaterDomain.Compile(new(
        new(new(1, 1), new(1, 100), MapRowDirection.PositiveZ, MapHeightDatum.WorldY0), rects, []));

    [Fact]
    public void LargeBodyInOneRectangleFitsTheDefaultPreparedAllowance()
    {
        const int size = 20_000;
        var domain = Compile(Enumerable.Range(0, size).Select(i => new MapWaterRect(2 * i, 0, 2 * i + 1, 1)).ToArray());
        var rectangle = Compile(new MapWaterRect(0, 0, 2 * size, 1));
        var admission = new MapSceneAdmission(new());
        using var active = admission.Enter();
        using (var overlap = new MapWaterFootprintOverlap(domain))
            Assert.True(overlap.Meets(rectangle, new MapWaterWorkBudget(new MapWaterCompileLimits().MaxPairChecks)));
        Assert.Equal(0, admission.WorkspaceBytes);
        Assert.Equal(0, admission.RetainedBytes);
    }

    [Fact]
    public void IndexedRectangleVisitsAndFirstPairRefusalMatchTheNativeTrace()
    {
        var domain = Compile(Enumerable.Range(0, 16).Select(i => new MapWaterRect(2 * i, 0, 2 * i + 1, 1)).ToArray());
        using var overlap = new MapWaterFootprintOverlap(domain);
        var budget = new MapWaterWorkBudget(3, compile: true);
        var rows = new List<string>();
        Add("outside", new(64, 0, 65, 1), budget);
        Add("gap-at-limit", new(1, 0, 2, 1), budget);
        var refusal = Assert.Throws<MapWaterCapacityException>(() => overlap.Meets(Compile(new MapWaterRect(1, 0, 2, 1)), budget));
        var refused = refusal.Finding;
        rows.Add(FormattableString.Invariant($"gap-over-limit\t{(int?)refused.Reason}\t{refused.Budget}\t{refused.ActualCount}\t{refused.Limit}"));
        Add("hit", new(0, 0, 1, 1), new());
        const string file = "water-footprint-work.tsv";
        if (Environment.GetEnvironmentVariable("KE_WATER_BODY_UPDATE") is { } output)
            File.WriteAllText(Path.Combine(output, file), string.Join('\n', rows) + "\n");
        else
            Assert.Equal(File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", file)), rows);

        void Add(string label, MapWaterRect rectangle, MapWaterWorkBudget work)
        {
            bool hit = overlap.Meets(Compile(rectangle), work);
            rows.Add(FormattableString.Invariant($"{label}\t{(hit ? 1 : 0)}\t{work.Charged}"));
        }
    }

    [Theory]
    [InlineData(64)]
    [InlineData(128)]
    public void FootprintQueriesSweepOnlyNearPieces(int size)
    {
        var domain = Compile(Enumerable.Range(0, size).Select(i => new MapWaterRect(2 * i, 0, 2 * i + 1, 1)).ToArray());
        using var search = new MapWaterFootprintOverlap(domain);
        var work = new MapWaterWorkBudget();
        long before = MapWaterDomain.ThreadOverlapSweepRows;
        for (int i = 0; i < size; i++)
        {
            Assert.False(search.Meets(Compile(new MapWaterRect(2 * i + 1, 0, 2 * i + 2, 1)), work));
            Assert.True(search.Meets(Compile(new MapWaterRect(2 * i, 0, 2 * i + 1, 1)), work));
        }
        Assert.InRange(MapWaterDomain.ThreadOverlapSweepRows - before, 1, 4L * size);
        Assert.InRange(work.Charged, 1, 64L * size);
    }
}
