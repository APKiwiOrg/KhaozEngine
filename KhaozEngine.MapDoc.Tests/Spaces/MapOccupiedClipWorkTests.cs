using System;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Tests.MapDoc;
using KhaozEngine.Tests.MapDoc.Spaces;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapOccupiedClipWorkTests
{
    [Theory]
    [InlineData(32, false)]
    [InlineData(64, false)]
    [InlineData(32, true)]
    public void LongOccupiedCutChargesEachHalfPlaneBeforeClipping(int corners, bool difference)
    {
        static MapWideXz P(long x, long z) => new(MapWideRational.From(x), MapWideRational.From(z));
        var subject = Enumerable.Range(0, corners).Select(x => P(x, (long)x * x)).ToArray();
        const long extent = 8192;
        int side = corners / 4;
        long Step(int i) => 2 * extent * i / side;
        var clip = Enumerable.Range(0, 4).SelectMany(edge => Enumerable.Range(0, side).Select(i => edge switch
        {
            0 => P(-extent + Step(i), -extent),
            1 => P(extent, -extent + Step(i)),
            2 => P(extent - Step(i), extent),
            _ => P(-extent, extent - Step(i)),
        })).ToArray();
        long cost = (long)corners * (corners + 1) * (difference ? 2 : 1);

        var work = new MapOccupiedClipWork(cost);
        if (difference)
            Assert.Empty(MapOccupiedPartitions.Difference(subject, clip, work));
        else
            Assert.Equal(subject, MapOccupiedPartitions.Intersect(subject, clip, work));
        Assert.Equal(cost, work.Charged);

        var over = new MapOccupiedClipWork(cost - 1);
        var refusal = Assert.Throws<MapDocumentException>(() =>
        {
            if (difference)
                _ = MapOccupiedPartitions.Difference(subject, clip, over).ToArray();
            else
                _ = MapOccupiedPartitions.Intersect(subject, clip, over);
        });
        Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, refusal.Reason);
        Assert.Equal("MaxOccupiedClipWork", refusal.Budget);
        Assert.Equal(cost, refusal.ActualCount);
        Assert.Equal(cost - 1, refusal.Limit);
    }

    [Theory]
    [InlineData(1, 32, 30, false)]
    [InlineData(36, 24, 10, false)]
    [InlineData(1, 32, 36, true)]
    public void OrdinaryRoundRoomsRemainWithinTheDefaultWorkAllowances(int rooms, int corners, int diameter, bool water)
    {
        var view = MapRoundRoomFixtures.View(rooms, corners, diameter, cellMetres: 3);

        Assert.Empty(MapPrismCoverage.ValidateFindings(view, new()));
        if (water)
        {
            var result = Assert.Single(MapWaterCompiler.Compile(view, MapRoundRoomFixtures.Water(diameter)));
            Assert.Equal(MapWaterCompileStatus.Complete, result.Status);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NativeOccupiedCutReceiptKeepsTheInclusiveLimit(bool difference)
    {
        static MapWideXz P(long x, long z) => new(MapWideRational.From(x), MapWideRational.From(z));
        const int side = 48;
        var longOutline = Enumerable.Range(0, 4).SelectMany(edge => Enumerable.Range(0, side).Select(i => edge switch
        {
            0 => P(i, 0),
            1 => P(side, i),
            2 => P(side - i, side),
            _ => P(0, side - i),
        })).ToArray();
        MapWideXz[] triangle = [P(1, 1), P(2, 1), P(1, 2)];
        MapWideXz[] enclosing = [P(-1, -1), P(side + 1, -1), P(side + 1, side + 1), P(-1, side + 1)];
        int corners = longOutline.Length;
        int cost = difference ? (enclosing.Length + 2 * corners) * (corners + 1) : corners * (triangle.Length + 1);
        long initial = MapOccupiedClipWork.Limit - cost;
        var rows = new StringBuilder();
        foreach (long seed in new[] { initial, initial + 1 })
        {
            var work = new MapOccupiedClipWork();
            work.Charge(checked((int)seed - 1));
            var refusal = Record.Exception(() =>
            {
                if (difference)
                {
                    var inside = MapOccupiedPartitions.Intersect(longOutline, enclosing, work);
                    _ = MapOccupiedPartitions.Difference(longOutline, inside, work).ToArray();
                }
                else
                    _ = MapOccupiedPartitions.Intersect(triangle, longOutline, work);
            });
            var finding = refusal is null ? null : Assert.IsType<MapDocumentException>(refusal);
            if (seed == initial)
            {
                Assert.Null(finding);
                Assert.Equal(MapOccupiedClipWork.Limit, work.Charged);
            }
            else
            {
                Assert.NotNull(finding);
                Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, finding.Reason);
                Assert.Equal("MaxOccupiedClipWork", finding.Budget);
                Assert.Equal(1_048_577, finding.ActualCount);
                Assert.Equal(1_048_576, finding.Limit);
            }
            rows.Append(FormattableString.Invariant(
                $"{seed}\t{work.Charged}\t{finding?.Reason.ToString() ?? "-"}\t{finding?.Budget ?? "-"}\t{finding?.ActualCount ?? 0}\t{finding?.Limit ?? 0}\n"));
        }
        string file = difference ? "prism-difference-work.tsv" : "prism-intersection-work.tsv";
        if (Environment.GetEnvironmentVariable("KE_PRISM_CLIP_WORK_UPDATE") is { } output)
            File.WriteAllText(Path.Combine(output, file), rows.ToString());
        else
            Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", file)).ReplaceLineEndings("\n"), rows.ToString());
    }

    [Fact]
    public void WidePartitionReturnsTheLongRoomClipRefusal()
    {
        var set = MapOccupiedPartitionRefusalTests.Scene(1);
        var patch = set.Patches.Values.Single();
        var prism = patch.Records.OfType<MapPrismDomain>().Single();
        var frame = prism.Footprint.Frame with { CellUnitMetres = new(1, 4096) };
        var corners = Enumerable.Range(0, 48).Select(x => MapLatticeAddress.Corner(100 + 40 * x, 100 + x * x)).ToArray();
        var outline = new MapWaterDomainDoc(frame, [], [new(corners)]);
        patch.Records[patch.Records.IndexOf(prism)] = prism with { Footprint = outline };
        var view = MapOccupiedPartitionRefusalTests.View(set);
        var min = new MapExactXz(new(0, 1), new(0, 1));
        var max = new MapExactXz(new(1, 1), new(1, 1));

        var result = MapOccupiedPartitions.BuildWide(view, min, max, new(), false, clips: new(0));

        Assert.Empty(result.Pieces);
        Assert.Equal(MapRefinementStatus.CapacityExceeded, result.Status);
        var finding = Assert.IsType<MapDocumentFinding>(result.Finding);
        Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, finding.Reason);
        Assert.Equal("MaxOccupiedClipWork", finding.Budget);
        Assert.Equal(4, finding.ActualCount);
        Assert.Equal(0, finding.Limit);
        Assert.Equal(MapRefinementStatus.Complete, MapOccupiedPartitions.BuildWide(view, min, max, new(), false).Status);
    }
}
