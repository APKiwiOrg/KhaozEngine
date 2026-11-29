using System;
using System.Linq;
using JoltSpike.Cost;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt.Cost;

public sealed class CostRecipeTests
{
    [Fact]
    public void MatchedPhysicsReceiptRejectsMissingPhases()
    {
        var a = new WorkObservation("tile", "Bepu", "digest", 1, 1, 3, 2, 1);
        var b = a with { Backend = "Jolt" };
        var receipt = new PhysicsCostSummary([a, b], []);
        Assert.True(receipt.Matched);
        Assert.Empty(receipt.AttributionSamples);
        foreach (WorkObservation incomplete in new[]
        {
            b with { Digest = "different" },
            b with { Commands = 0 },
            b with { Steps = 0 },
            b with { Queries = 0 },
            b with { CopiedResults = 0 },
            b with { OrderedResults = 0 },
        })
            Assert.False((receipt with { Observations = [a, incomplete] }).Matched);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("recipe")]
    [InlineData("digest")]
    [InlineData("host")]
    [InlineData("flags")]
    public void CostSamplesComparePairedCasesAndUseNearestRank(string? mismatch)
    {
        long[] baseline = Enumerable.Range(1, 20).Reverse().Select(i => (long)i).ToArray();
        long[] candidate = baseline.Select(i => i <= 10 ? i : i * 2).ToArray();
        var match = new CostIdentity("tile", "digest", "host", "Release/precise");
        var changed = mismatch switch
        {
            "recipe" => match with { Recipe = "active-dynamics" },
            "digest" => match with { Digest = "different" },
            "host" => match with { Host = "different" },
            "flags" => match with { Flags = "Debug" },
            _ => match,
        };

        if (mismatch is not null)
        {
            Assert.Throws<ArgumentException>(() => CostSamples.Compare(match, baseline, changed, candidate));
            return;
        }

        var result = CostSamples.Compare(match, baseline, changed, candidate);
        Assert.Equal(19, result.BaselineP95);
        Assert.Equal(38, result.CandidateP95);
        Assert.Equal(16d / 10.5, result.P50Ratio);
        Assert.Equal(2, result.P95Ratio);
    }

    [Fact]
    public void ClothRecipeIncludesEveryWearerAndReplacementWindow()
    {
        ClothCostRecipe recipe = ClothCostRecipe.Read(CostFixtures.PathFor("wearer-32.json"));
        Assert.Equal(new[] { 144, 60 }, recipe.Rates);
        Assert.Equal(4, (int)(ClothCostRecipe.ClothClockSeconds(6, 144) * recipe.SimulationRate));
        Assert.Equal(12, (int)(ClothCostRecipe.ClothClockSeconds(6, 60) * recipe.SimulationRate));
        Assert.Equal(1, recipe.Cloth);
        Assert.Equal(15, recipe.Swing);
        Assert.Equal(16, recipe.Held);
        Assert.Equal(new[] { "body-only", "full-fallback", "mixed" }, recipe.Controls);
        Assert.Equal(new[] { "steady", "handoff", "replacement" }, recipe.Frames.Select(frame => frame.Phase));
    }
}
