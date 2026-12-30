using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapRingChargeTraceTests
{
    private static readonly string[] Themes = ["quad", "random", "comb", "long"];

    [Fact]
    public void RingFaultsAndPairChargesMatchTheNativeSweep()
    {
        var rows = new List<string> { "theme\tcase\tfault\tcharged\tbelow\tbelow-charged" };
        for (int theme = 0; theme < Themes.Length; theme++)
            for (int index = 0; index < 160; index++)
            {
                var ring = Ring(theme, index);
                var (fault, charged) = Check(ring, MapWaterDomain.MaxPairChecks);
                var (below, spent) = charged == 0 ? (fault, 0) : Check(ring, charged - 1);
                rows.Add(FormattableString.Invariant($"{Themes[theme]}\t{index}\t{fault}\t{charged}\t{below}\t{spent}"));
            }
        const string name = "space-ring-charges.tsv";
        if (Environment.GetEnvironmentVariable("KE_MAP_SPACES_UPDATE") is { } update)
            File.WriteAllText(Path.Combine(update, name), string.Join('\n', rows) + "\n");
        else
            Assert.Equal(File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", name)), rows);
    }

    private static (string Fault, long Charged) Check(MapExactXz[] corners, long limit)
    {
        var budget = new MapWaterWorkBudget(limit);
        var ring = corners.Select(MapWideXz.From).ToArray();
        if (MapWaterPolygons.IsCollinear(ring)) return ("flat", budget.Charged);
        try { return (MapWaterPolygons.IsSimple(corners, ring, budget, out _) ? "simple" : "crosses", budget.Charged); }
        catch (MapDocumentException error) when (error.Reason == MapDocumentRefusal.WorkCapacityExceeded)
        { return ("budget", budget.Charged); }
    }

    private static MapExactXz[] Ring(int theme, int index)
    {
        var dice = new MapGroundRandom(0x72696e6773UL + (ulong)theme, index);
        var points = new List<(int X, int Z)>();
        if (theme < 2)
        {
            int count = theme == 0 ? 4 : 5 + dice.Below(6), side = theme == 0 ? 4 : 9;
            for (int i = 0; i < count; i++)
            {
                int x = dice.Below(side);
                points.Add((x, dice.Below(side)));
            }
        }
        else
        {
            int teeth = theme == 2 ? 4 + dice.Below(20) : 30 + dice.Below(80);
            for (int i = 0; i < teeth; i++) points.Add((2 * i, 12 + dice.Below(12)));
            for (int i = teeth - 1; i >= 0; i--) points.Add((2 * i, dice.Below(12)));
            if (dice.Below(4) != 0)
            {
                int moved = dice.Below(points.Count), x = dice.Below(2 * teeth);
                points[moved] = (x, dice.Below(24));
            }
            if (dice.Below(2) == 0) points = points.Select(p => (p.Z, p.X)).ToList();
        }
        return points.Select(p => new MapExactXz(new(p.X, 1), new(p.Z, 1))).ToArray();
    }
}
