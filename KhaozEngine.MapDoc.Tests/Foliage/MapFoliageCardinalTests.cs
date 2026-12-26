using System.Linq;
using KhaozEngine.MapDoc.Foliage;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Foliage;

public sealed class MapFoliageCardinalTests
{
    [Theory]
    [InlineData("chunk-border")]
    [InlineData("negative-coordinates")]
    [InlineData("hole")]
    [InlineData("solid-and-roof-owners")]
    [InlineData("indoor-room")]
    [InlineData("bound-edge")]
    [InlineData("turned-neighbour")]
    public void SharedOutcomes_MatchEveryDecisionAndSample(string name) =>
        MapFoliagePreparedAnswers.Compare(MapFoliageReferenceCases.All[name](),
            new() { CardinalWork = new() { EveryNeighbourForTests = true } });

    [Theory]
    [InlineData(0.125f, 1.5f)]
    [InlineData(2.875f, 1.5f)]
    [InlineData(1.5f, 0.125f)]
    [InlineData(1.5f, 2.875f)]
    public void SharedOutcomes_KeepRefusalsBeyondTheFade(float x, float z)
    {
        var fixture = MapFoliageReferenceCases.Pocket(3, 3, 0.5f);
        var context = FoliageFixtures.Context(fixture);
        var layer = context.Foliage!.Layers.Single();
        var prepared = MapFoliageClearance.Prepare(context, layer, new(0, 0), new());
        var sample = prepared.Support.Sample(x, z);
        Assert.Equal((MapFoliageStatus.Complete, MapFoliageReason.Accepted), (sample.Status, sample.Reason));

        var refused = prepared.Evaluate(sample, x, z, new() { EveryNeighbourForTests = true });
        Assert.Equal((MapFoliageStatus.Unavailable, MapFoliageReason.Refused), (refused.Status, refused.Reason));
        Assert.Equal(refused, prepared.Evaluate(sample, x, z));
        Assert.Equal(refused, prepared.Evaluate(sample, x, z));
    }

    [Fact]
    [Trait("Issue", "2291")]
    public void CardinalChecks_ScaleWithDistinctCellsAtBothDensities()
    {
        var fixture = MapFoliageReferenceCases.All["chunk-border"]().Capture();
        var layer = fixture.Foliage!.Layers.Single();
        var cells = Enumerable.Range(1, 4).SelectMany(z => Enumerable.Range(1, 4).Select(x => (X: x, Z: z))).ToArray();
        var neighbours = cells.SelectMany(c => new[] { (c.X - 1, c.Z), (c.X + 1, c.Z), (c.X, c.Z - 1), (c.X, c.Z + 1) })
            .ToHashSet();

        long sparse = Checks(false);
        long dense = Checks(true);
        Assert.Equal(neighbours.Count, sparse);
        Assert.Equal(sparse, dense);

        long Checks(bool twice)
        {
            var work = new MapFoliageCardinalWork();
            var prepared = MapFoliageClearance.Prepare(fixture, layer, new(0, 0), new());
            Assert.Equal(MapFoliageStatus.Complete, prepared.Status);
            foreach (var (x, z) in cells)
            {
                Evaluate(x + 0.125f, z + 0.125f);
                if (twice) Evaluate(x + 0.75f, z + 0.75f);
            }
            return work.Checks;

            void Evaluate(float x, float z)
            {
                var point = prepared.Support.Sample(x, z);
                Assert.Equal((MapFoliageStatus.Complete, MapFoliageReason.Accepted), (point.Status, point.Reason));
                Assert.Equal(MapFoliageStatus.Complete, prepared.Evaluate(point, x, z, work).Status);
            }
        }
    }
}
