using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.MapDoc;
using KhaozEngine.Tests.MapDoc.Foliage;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapFoliageSparseFloorTests
{
    static readonly MapExactXz Min = new(new(0, 1), new(0, 1));
    static readonly MapExactXz Max = new(new(64, 1), new(64, 1));

    [Fact]
    public void SparseDiscoveryVisitsOnlyPresentCellsInGridOrder()
    {
        var (surface, view, layer) = SparseRow();
        var exact = Discover(exact: true);
        var indexed = Discover(exact: false);
        Assert.True(exact.Visits > 4096);
        Assert.Equal(2, indexed.Visits);
        Assert.Equal(new (long, long)[] { (2, 2), (61, 2) }, exact.Cells);
        Assert.Equal(exact.Cells, indexed.Cells);

        (long Visits, (long, long)[] Cells) Discover(bool exact)
        {
            using var observed = new MapFoliageEvaluationWork { EveryCellForTests = exact }.ObserveForTests();
            var builder = new MapFoliageSupportBuilder(view, new Dictionary<string, MapPaintRegionSet>(),
                [surface], layer, new(0, 0), new(), null);
            var grid = builder.GridForTests(surface, Min, Max);
            return (builder.CellsVisitedForTests, grid.Cells.Keys.ToArray());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OversizeSparseGridRefusesBeforeDiscovery(bool exact)
    {
        var (surface, view, layer) = SparseRow();
        using var observed = new MapFoliageEvaluationWork { EveryCellForTests = exact }.ObserveForTests();
        var builder = new MapFoliageSupportBuilder(view, new Dictionary<string, MapPaintRegionSet>(),
            [surface], layer, new(0, 0), new(MaxFaces: 1), null);
        Assert.Equal(MapFoliageStatus.CapacityExceeded,
            Assert.Throws<MapFoliageRefusal>(() => builder.GridForTests(surface, Min, Max)).Status);
        Assert.Equal(0, builder.CellsVisitedForTests);
    }

    static (MapSurfaceRef Surface, MapScopedSurfaces View, MapFoliageLayer Layer) SparseRow()
    {
        var (surface, patch) = CompilerFixtures.Row(MapPresencePolicy.Native, Enumerable.Range(0, 64)
            .Select(i => (CompilerFixtures.Full, i == 2 || i == 61)).ToArray());
        patch.CellMinZ = 2;
        var set = new MapSurfaceSet();
        set.Refs.Add(surface);
        set.Patches.Add(patch.Key, patch);
        var layer = FoliageFixtures.Clearance("door").Document.Foliage!.Layers.Single();
        return (surface, MapScopedSurfaces.CompleteView(set), layer);
    }
}
