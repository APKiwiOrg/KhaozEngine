using System.Linq;
using System.Text.Json;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt.Cost;

public sealed class CostRoundTwoTests
{
    [Fact]
    public void PhysicsReceiptDistinguishesScoreAndAttributionWithoutTakingSamplesInSmoke()
    {
        using var receipt = JsonDocument.Parse(CostSmokeReceipts.Read("physics"));
        var result = receipt.RootElement.GetProperty("result");
        Assert.Equal(0, result.GetProperty("scoringSamples").GetArrayLength());
        Assert.Equal(0, result.GetProperty("attributionSamples").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, receipt.RootElement.GetProperty("clockFrequencyHz").ValueKind);
    }

    [Fact]
    public void ColdLedgerCountsRealNativeCooksAndExplainsBepuUnmanagedAttribution()
    {
        using var receipt = JsonDocument.Parse(CostSmokeReceipts.Read("physics"));
        var cases = receipt.RootElement.GetProperty("result").GetProperty("coldWork").EnumerateArray().ToArray();
        Assert.Equal(4, cases.Length);
        Assert.All(cases, row =>
        {
            if (row.GetProperty("backend").GetString() == "Jolt")
            {
                var native = row.GetProperty("native");
                Assert.True(native.GetProperty("shapeCooks").GetUInt64() > 0);
                Assert.True(native.GetProperty("bridgeBytes").GetUInt64() > 0);
            }
            else
            {
                var unmanaged = row.GetProperty("unmanaged");
                Assert.Equal("not-applicable", unmanaged.GetProperty("kind").GetString());
                Assert.NotEmpty(unmanaged.GetProperty("reason").GetString()!);
            }
        });
    }

    [Fact]
    public void ClothSmokeExecutesEveryRungAndCohortAtBothRates()
    {
        using var receipt = JsonDocument.Parse(CostSmokeReceipts.Read("cloth"));
        var rows = receipt.RootElement.GetProperty("result").GetProperty("observations").EnumerateArray().ToArray();
        var crowd = rows.Where(row => row.GetProperty("control").GetString() != "single-cape").ToArray();
        int[] sizes = [1, 2, 4, 8, 16, 32];
        string[] controls = ["body-only", "full-fallback", "mixed"];
        string[] phases = ["handoff", "replacement", "steady"];
        Assert.Equal(2 * sizes.Length * controls.Length * phases.Length, crowd.Length);
        foreach (int rate in new[] { 60, 144 })
        {
            var screen = rows.Where(row => row.GetProperty("rateHz").GetInt32() == rate &&
                row.GetProperty("control").GetString() == "single-cape").ToArray();
            Assert.Equal(Enumerable.Range(1, 24), screen.Select(row => row.GetProperty("frame").GetInt32()));
            foreach (int size in sizes)
                foreach (string control in controls)
                {
                    var run = crowd.Where(row => row.GetProperty("rateHz").GetInt32() == rate &&
                        row.GetProperty("posedWearers").GetInt32() == size &&
                        row.GetProperty("control").GetString() == control).ToArray();
                    Assert.Equal(phases, run.Select(row => row.GetProperty("phase").GetString()).Order());
                    if (control == "mixed")
                    {
                        Assert.All(run, row =>
                        {
                            Assert.True(row.GetProperty("detailedVertices").GetInt32() > 0);
                            Assert.Equal(size, row.GetProperty("fallbackWearers").GetInt32());
                        });
                        var replacement = Assert.Single(run, row => row.GetProperty("phase").GetString() == "replacement");
                        Assert.Equal("None", replacement.GetProperty("replacementProof").GetProperty("status").GetString());
                    }
                }
        }
    }

    [Fact]
    public void CertifiedZeroSubstepRetryRetainsTheExtrapolationWitness()
    {
        using var receipt = JsonDocument.Parse(CostSmokeReceipts.Read("cloth"));
        var row = Assert.Single(receipt.RootElement.GetProperty("result").GetProperty("observations").EnumerateArray(),
            frame => frame.GetProperty("control").GetString() == "single-cape" &&
                frame.GetProperty("rateHz").GetInt32() == 144 && frame.GetProperty("frame").GetInt32() == 6);
        Assert.Equal(0, row.GetProperty("fixedSteps").GetInt32());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("fixedProof").ValueKind);
        var display = row.GetProperty("displayProof");
        Assert.Equal("None", display.GetProperty("status").GetString());
        Assert.True(display.GetProperty("broadVisits").GetInt32() > 0);
        Assert.True(display.GetProperty("retried").GetBoolean());
        var original = display.GetProperty("refusedPrediction");
        Assert.Equal("VisibleSupport", original.GetProperty("status").GetString());
        Assert.NotEqual(0ul, original.GetProperty("witness").GetProperty("support").GetUInt64());
    }

    [Fact]
    public void ClothSmokeReportsUntimedPhaseCoverageAcrossTheCallerWindow()
    {
        using var receipt = JsonDocument.Parse(CostSmokeReceipts.Read("cloth"));
        var frame = Assert.Single(receipt.RootElement.GetProperty("result").GetProperty("observations").EnumerateArray(),
            row => row.GetProperty("control").GetString() == "mixed" && row.GetProperty("posedWearers").GetInt32() == 32 &&
                row.GetProperty("rateHz").GetInt32() == 60 && row.GetProperty("phase").GetString() == "steady");
        var window = frame.GetProperty("window");
        Assert.Equal(JsonValueKind.Null, window.GetProperty("start").ValueKind);
        Assert.Equal(JsonValueKind.Null, window.GetProperty("end").ValueKind);
        var spans = window.GetProperty("spans").EnumerateArray().ToArray();
        Assert.Equal(new[] { "contact", "draw", "material", "surface", "transport" },
            spans.Select(span => span.GetProperty("phase").GetString()).Distinct().Order());
        Assert.All(spans, span =>
        {
            Assert.Equal(JsonValueKind.Null, span.GetProperty("start").ValueKind);
            Assert.Equal(JsonValueKind.Null, span.GetProperty("end").ValueKind);
        });
    }

}
