using System;
using System.IO;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapPrismFragmentWorkTests
{
    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public void DividedFloorClipsOnlyIntersectingFragmentBounds(int side)
    {
        using var fragments = new MapPrismUncoveredFragments([P(0, 0), P(side, 0), P(side, side), P(0, side)]);
        var work = new MapPrismFragmentWork();
        for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++)
            {
                MapWideXz a = P(x, z), b = P(x + 1, z), c = P(x + 1, z + 1), d = P(x, z + 1);
                var bounds = MapWaterPolygons.Bounds.Of(a, c);
                fragments.Subtract([a, b, c], bounds, work);
                fragments.Subtract([a, c, d], bounds, work);
            }
        Assert.False(fragments.HasUncovered);
        Assert.InRange(work.Clips, 1, 4L * side * side);
    }

    [Fact]
    public void RefusesBeforeClippingWhenTheVisitedBoundsAndClipExceedTheLimit()
    {
        using var fragments = new MapPrismUncoveredFragments([P(0, 0), P(2, 0), P(2, 2), P(0, 2)]);
        var work = new MapPrismFragmentWork(19);
        fragments.Subtract([P(4, 4), P(5, 4), P(5, 5)], MapWaterPolygons.Bounds.Of(P(4, 4), P(5, 5)), work);
        var error = Assert.Throws<MapDocumentException>(() =>
            fragments.Subtract([P(0, 0), P(1, 0), P(1, 1)], MapWaterPolygons.Bounds.Of(P(0, 0), P(1, 1)), work));
        Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, error.Reason);
        Assert.Equal("MaxPrismFragmentWork", error.Budget);
        Assert.Equal(20, error.ActualCount);
        Assert.Equal(19, error.Limit);
        Assert.Equal(0, work.Clips);
        Assert.True(fragments.HasUncovered);
    }

    [Fact]
    public void NativeFragmentReceiptKeepsTheInclusiveLimitAndClippingCount()
    {
        var rows = new StringBuilder();
        foreach (int seed in new[] { 1_048_556, 1_048_557 })
        {
            var admission = new MapSceneAdmission(new());
            using var validation = new MapPrismValidationWorkspace(admission, new MapRoofPreparationCounts(), 0);
            long baseline = admission.WorkspaceBytes;
            using var fragments = new MapPrismUncoveredFragments([P(0, 0), P(2, 0), P(2, 2), P(0, 2)]);
            var work = new MapPrismFragmentWork();
            work.Clip(seed, 1);
            fragments.Subtract([P(4, 4), P(5, 4), P(5, 5)], MapWaterPolygons.Bounds.Of(P(4, 4), P(5, 5)), work);
            var refusal = Record.Exception(() =>
                fragments.Subtract([P(0, 0), P(1, 0), P(1, 1)], MapWaterPolygons.Bounds.Of(P(0, 0), P(1, 1)), work));
            var finding = refusal is null ? null : Assert.IsType<MapDocumentException>(refusal);
            rows.Append(FormattableString.Invariant(
                $"{seed}\t{work.Charged}\t{finding?.Reason.ToString() ?? "-"}\t{finding?.Budget ?? "-"}\t{finding?.ActualCount ?? 0}\t{finding?.Limit ?? 0}\t{admission.PeakBytes - baseline}\n"));
        }
        const string file = "prism-fragment-work.tsv";
        if (Environment.GetEnvironmentVariable("KE_PRISM_FRAGMENT_WORK_UPDATE") is { } output)
            File.WriteAllText(Path.Combine(output, file), rows.ToString());
        else
            Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", file)).ReplaceLineEndings("\n"), rows.ToString());
    }

    static MapWideXz P(long x, long z) => new(MapWideRational.From(x), MapWideRational.From(z));
}
