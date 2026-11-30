using System.Linq;
using System.Text.Json;
using JoltSpike.Cost;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt.Cost;

[Collection(JoltCostProbeCollection.Name)]
public sealed class ClothCampaignTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LargestMixedCohortRecordsTheRequestedPassAtBothRatesWithoutClocks(bool attribute)
    {
        var recipe = ClothCostRecipe.Read(CostFixtures.PathFor("wearer-32.json")) with { Controls = ["mixed"] };
        var pass = attribute ? ClothCostPass.Attribution : ClothCostPass.Scoring;
        var result = WearableCost.Run(recipe, pass, recipe.Frames.Length, countOnly: true);

        Assert.Equal(attribute ? "attribution" : "scoring", result.Pass);
        Assert.Empty(result.Samples);
        Assert.Equal(recipe.Rates.Order(), result.Observations.Select(row => row.RateHz).Distinct().Order());
        Assert.Equal(recipe.Rates.Length * recipe.Frames.Length, result.Observations.Length);

        Assert.All(result.Observations, row =>
        {
            Assert.Equal(recipe.WearerCeiling, row.PosedWearers);
            Assert.Equal("mixed", row.Control);
            Assert.Equal(default, row.Window);
            Assert.Null(row.AttributionRefusal);
        });
        var observations = JsonSerializer.SerializeToElement(result.Observations, CostFixtures.Json).EnumerateArray().ToArray();
        Assert.All(observations, row =>
        {
            var totals = row.GetProperty("phaseTotals");
            var native = row.GetProperty("nativeWork");
            if (attribute)
            {
                Assert.Equal(JsonValueKind.Object, native.ValueKind);
                Assert.NotEmpty(totals.EnumerateArray());
            }
            else
            {
                Assert.Equal(JsonValueKind.Null, native.ValueKind);
                Assert.Equal(JsonValueKind.Null, totals.ValueKind);
            }
        });
        if (attribute)
        {
            var phases = observations.SelectMany(row => row.GetProperty("phaseTotals").EnumerateArray()).ToArray();
            Assert.Contains(phases, phase => phase.GetProperty("switchCount").GetUInt64() > 1);
            Assert.All(phases, phase => Assert.Equal(JsonValueKind.Null, phase.GetProperty("exclusiveWallTicks").ValueKind));
        }
    }
}
