using System;
using System.Collections.Generic;
using System.IO;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.Terrain;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapPlantScanTraceTests
{
    private const int Cases = 150;
    private static readonly string[] Themes = ["plain", "area", "far", "refusals"];

    [Fact]
    public void CandidatesOfAChunkMatchTheNativeScan()
    {
        var rows = new List<string> { "theme\tcase\tstatus\tclipped\toff\ton\tunavailable\tsha256" };
        var groups = new List<string> { "group\tcount\titems\tkinds\tsha256" };
        string? dump = Environment.GetEnvironmentVariable("KE_MAP_PLANTS_DUMP");
        var details = new List<string>();
        var words = new MapGroundWords();
        for (int theme = 0; theme < Themes.Length; theme++)
        {
            var group = new MapGroundGroup();
            long candidates = 0;
            for (int index = 0; index < Cases; index++)
            {
                var made = MapPlantScanCase.Make((MapPlantScanTheme)theme, index);
                words.Clear();
                var counts = new int[4];
                var (status, range, clip) = Begin(made);
                words.Add((int)status);
                group.Tally(10 + (int)status);
                if (range is { } lattice)
                {
                    var evaluator = MapPlantScanCase.Evaluator(made.Layer);
                    for (long z = lattice.MinZ; z <= lattice.MaxZ; z++)
                        for (long x = lattice.MinX; x <= lattice.MaxX; x++)
                        {
                            var c = evaluator.Candidate((int)x, (int)z);
                            var (place, density) = Place(made, clip, c, counts);
                            counts[place]++;
                            group.Tally(place);
                            words.Add(c.X);
                            words.Add(c.Z);
                            words.Add(c.WorldX);
                            words.Add(c.WorldZ);
                            words.Add(place);
                            words.Add(density);
                            candidates++;
                            if (dump is not null)
                                details.Add(FormattableString.Invariant(
                                    $"{Themes[theme]}\t{index}\t{c.X}\t{c.Z}\t{BitConverter.SingleToUInt32Bits(c.WorldX)}\t{BitConverter.SingleToUInt32Bits(c.WorldZ)}\t{place}\t{density}"));
                        }
                }
                string digest = words.Digest();
                group.Add(digest);
                rows.Add(FormattableString.Invariant(
                    $"{Themes[theme]}\t{index}\t{(int)status}\t{counts[0]}\t{counts[1]}\t{counts[2]}\t{counts[3]}\t{digest}"));
            }
            groups.Add(group.Row(Themes[theme], candidates));
        }
        if (dump is not null) File.WriteAllLines(Path.Combine(dump, "scan.managed.tsv"), details);
        Fixture("plant-scan-cases.tsv", rows);
        Fixture("plant-scan-groups.tsv", groups);
    }

    // The status before the first candidate, and the addresses and clip that Query would scan.
    private static (MapFoliageStatus, MapFoliageLatticeRange?, RectArea) Begin(MapPlantScanCase made)
    {
        try
        {
            RectArea clip = MapFoliageDistribution.Rectangle(made.Layer, made.Chunk);
            if (made.Area is { } area)
            {
                clip = new(MathF.Max(clip.MinX, area.MinX), MathF.Max(clip.MinZ, area.MinZ),
                    MathF.Min(clip.MaxX, area.MaxX), MathF.Min(clip.MaxZ, area.MaxZ));
                if (clip.MinX >= clip.MaxX || clip.MinZ >= clip.MaxZ) return (MapFoliageStatus.Complete, null, clip);
            }
            var range = MapFoliageLatticeRange.Of(clip.MinX, clip.MinZ, clip.MaxX, clip.MaxZ, made.Layer.Spacing);
            return range.Count > made.MaxCandidates ? (MapFoliageStatus.CapacityExceeded, null, clip)
                : (MapFoliageStatus.Complete, range, clip);
        }
        catch (MapFoliageRefusal refusal) { return (refusal.Status, null, default); }
    }

    private static (int Place, long Density) Place(MapPlantScanCase made, RectArea clip, in GroundCoverCandidate c, int[] counts)
    {
        if (c.WorldX < clip.MinX || c.WorldX >= clip.MaxX || c.WorldZ < clip.MinZ || c.WorldZ >= clip.MaxZ) return (0, -1);
        MapFoliageLayer layer = made.Layer;
        float u = MapFoliageSupport.RasterCoordinate(c.WorldX, layer.OriginX, layer.CellSize);
        float v = MapFoliageSupport.RasterCoordinate(c.WorldZ, layer.OriginZ, layer.CellSize);
        if (u < 0 || v < 0 || u > layer.Width - 1 || v > layer.Depth - 1) return (1, -1);
        // The native scan never looks for another chunk, since its clip lies inside this one.
        Assert.Equal(made.Chunk, new(MapFoliageRasterReads.Owner(layer, c.WorldX, true), MapFoliageRasterReads.Owner(layer, c.WorldZ, false)));
        try { return (2, BitConverter.SingleToUInt32Bits(MapFoliageSupport.RasterDensity(layer, c.WorldX, c.WorldZ))); }
        catch (MapDocumentException)
        {
            counts[3]++;
            return (2, -1);
        }
    }

    private static void Fixture(string name, List<string> rows)
    {
        string? update = Environment.GetEnvironmentVariable("KE_MAP_PLANTS_UPDATE");
        if (update is not null)
            File.WriteAllText(Path.Combine(update, name), string.Join('\n', rows) + "\n");
        else
            Assert.Equal(File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", name)), rows);
    }
}
