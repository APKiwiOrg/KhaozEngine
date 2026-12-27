using System.Linq;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Scene;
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
            new() { EveryNeighbourForTests = true });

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

        MapFoliageSurfacePoint refused;
        using (new MapFoliageEvaluationWork { EveryNeighbourForTests = true }.ObserveForTests())
            refused = prepared.Evaluate(sample, x, z);
        Assert.Equal((MapFoliageStatus.Unavailable, MapFoliageReason.Refused), (refused.Status, refused.Reason));
        Assert.Equal(refused, prepared.Evaluate(sample, x, z));
        Assert.Equal(refused, prepared.Evaluate(sample, x, z));
    }

    [Fact]
    public void WarmNeighbours_DoNotNeedTheColdWorkspace()
    {
        var fixture = MapFoliageReferenceCases.WorkCase(0.5f, roomBound: false).Capture();
        var layer = fixture.Foliage!.Layers.Single();
        var prepared = MapFoliageClearance.Prepare(fixture, layer, new(0, 0), new());
        const float x = 2.5f, z = 2.5f;
        var point = prepared.Support.Sample(x, z);
        Assert.Equal(MapFoliageReason.Accepted, point.Reason);
        var admission = new MapSceneAdmission(new(MaxPreparedBytes: 0));
        MapSceneCapacityException before;
        using (admission.Enter()) before = Assert.Throws<MapSceneCapacityException>(() => prepared.Evaluate(point, x, z));
        var warm = prepared.Evaluate(point, x, z);
        using var active = admission.Enter();
        Assert.Equal(MapFoliageReason.Accepted, warm.Reason);
        Assert.Equal(warm, prepared.Evaluate(point, x, z));
        using var forceCold = new MapFoliageEvaluationWork { EveryNeighbourForTests = true }.ObserveForTests();
        var after = Assert.Throws<MapSceneCapacityException>(() => prepared.Evaluate(point, x, z));
        Assert.Equal(nameof(MapSceneLimits.MaxPreparedBytes), before.LimitName);
        Assert.True(before.Requested > before.Allowance);
        Assert.Equal((before.Requested, before.Allowance), (after.Requested, after.Allowance));
    }
}
