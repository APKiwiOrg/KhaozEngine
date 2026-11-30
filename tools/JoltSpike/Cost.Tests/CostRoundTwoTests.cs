using System.Linq;
using System.Text.Json;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt.Cost;

[Collection(JoltCostProbeCollection.Name)]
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

    [Theory]
    [InlineData("tile")]
    [InlineData("active-dynamics")]
    public void WarmPhysicsTickDoesNotAllocateNativeBridgeStorage(string recipe)
    {
        using var receipt = JsonDocument.Parse(CostSmokeReceipts.Read("physics"));
        var row = Assert.Single(receipt.RootElement.GetProperty("result").GetProperty("nativeWork").EnumerateArray(),
            row => row.GetProperty("case").GetString() == recipe);
        var counters = row.GetProperty("counters");
        Assert.Equal(0ul, counters.GetProperty("bridgeAllocations").GetUInt64());
        Assert.Equal(0ul, counters.GetProperty("bridgeBytes").GetUInt64());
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
        var result = receipt.RootElement.GetProperty("result");
        int vertices = result.GetProperty("referenceDetailedVertices").GetInt32();
        var rows = result.GetProperty("observations").EnumerateArray().ToArray();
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
                    if (control == "full-fallback")
                    {
                        Assert.All(run, row =>
                        {
                            Assert.Equal(12 * (size - 1), row.GetProperty("lowerTailJoints").GetInt32());
                            Assert.Equal(size * vertices, row.GetProperty("packedCapeVertices").GetInt32());
                        });
                    }
                    if (control == "mixed")
                    {
                        Assert.All(run, row =>
                        {
                            Assert.Equal(2, row.GetProperty("nativeSupportCount").GetInt32());
                            Assert.Equal(12 * (size - 1), row.GetProperty("lowerTailJoints").GetInt32());
                            Assert.Equal(size * vertices, row.GetProperty("packedCapeVertices").GetInt32());
                            Assert.Equal(size, row.GetProperty("fallbackWearers").GetInt32());
                            Assert.True(row.GetProperty("generation").GetUInt64() > 0);
                            Assert.Equal(vertices, row.GetProperty("archiveDetailVertices").GetInt32());
                            Assert.True(row.GetProperty("uploadMatchesMaterialShading").GetBoolean());
                        });
                    }
                }
        }
    }

    [Fact]
    public void LayeredFrameZeroReportsBothActualBindOutcomes()
    {
        using var receipt = JsonDocument.Parse(CostSmokeReceipts.Read("cloth"));
        var controls = receipt.RootElement.GetProperty("result").GetProperty("layeredBindControls").EnumerateArray().ToArray();
        Assert.Equal(12, controls.Length);
        foreach (int rate in new[] { 60, 144 })
            foreach (int size in new[] { 1, 2, 4, 8, 16, 32 })
            {
                var row = Assert.Single(controls, row => row.GetProperty("rateHz").GetInt32() == rate &&
                    row.GetProperty("cohortWearers").GetInt32() == size);
                Assert.Equal(0, row.GetProperty("frame").GetInt32());
                Assert.Equal(34, row.GetProperty("nativeProofSupportCount").GetInt32());
                bool accepted = row.GetProperty("accepted").GetBoolean();
                var proof = row.GetProperty("jolt");
                Assert.Equal(accepted, row.GetProperty("generation").GetUInt64() > 0);
                Assert.Equal(accepted ? "None" : "WorkLimit", proof.GetProperty("status").GetString());
                if (!accepted)
                {
                    Assert.True(proof.GetProperty("broadVisits").GetInt32() > 0);
                    Assert.Equal(512, proof.GetProperty("narrowCandidates").GetInt32());
                }
                var reference = row.GetProperty("reference");
                bool published = reference.GetProperty("published").GetBoolean();
                Assert.Equal(published ? "None" : "TransferRefused", reference.GetProperty("disposition").GetString());
                Assert.Equal(published ? "Accepted" : "SweepWork", reference.GetProperty("projection").GetString());
                Assert.True(reference.GetProperty("broadVisits").GetInt32() > 0);
                Assert.True(reference.GetProperty("narrowCandidates").GetInt32() > 0);
                if (!published)
                {
                    Assert.True(reference.GetProperty("sweepRefinements").GetInt32() > 0);
                    Assert.Equal(JsonValueKind.Null, reference.GetProperty("detailedProjection").ValueKind);
                    Assert.Equal(0, reference.GetProperty("detailedBroadVisits").GetInt32());
                }
                else Assert.Equal("Accepted", reference.GetProperty("detailedProjection").GetString());
            }
    }

    [Fact]
    public void HandoffCertifiesTheRealFallbackOrShowsTheDeclaredRefusal()
    {
        using var receipt = JsonDocument.Parse(CostSmokeReceipts.Read("cloth"));
        var rows = receipt.RootElement.GetProperty("result").GetProperty("observations").EnumerateArray().ToArray();
        foreach (int rate in new[] { 60, 144 })
            foreach (int size in new[] { 1, 2, 4, 8, 16, 32 })
            {
                var cohort = rows.Where(row => row.GetProperty("rateHz").GetInt32() == rate &&
                    row.GetProperty("posedWearers").GetInt32() == size &&
                    row.GetProperty("control").GetString() == "mixed").ToArray();
                var replacement = Assert.Single(cohort, row => row.GetProperty("phase").GetString() == "replacement");
                Assert.Equal("None", replacement.GetProperty("replacementProof").GetProperty("status").GetString());
                var previous = Assert.Single(cohort, row => row.GetProperty("phase").GetString() == "steady");
                var handoff = Assert.Single(cohort, row => row.GetProperty("phase").GetString() == "handoff");
                Assert.Equal(0, handoff.GetProperty("fixedSteps").GetInt32());
                Assert.Equal(previous.GetProperty("detailedVertices").GetInt32(), previous.GetProperty("archiveDetailVertices").GetInt32());
                Assert.Equal(size * previous.GetProperty("detailedVertices").GetInt32(),
                    previous.GetProperty("packedCapeVertices").GetInt32());
                var proof = handoff.GetProperty("displayProof");
                string? status = proof.GetProperty("status").GetString();
                Assert.True(handoff.GetProperty("handoffReferenceCertified").GetBoolean());
                Assert.Equal(4, handoff.GetProperty("frame").GetInt32());
                if (rate == 144)
                {
                    Assert.Equal("None", status);
                    Assert.True(handoff.GetProperty("handoffUsedFittedFallback").GetBoolean());
                    Assert.Equal(handoff.GetProperty("handoffFallbackDigest").GetString(),
                        handoff.GetProperty("publishedSurfaceDigest").GetString());
                    Assert.True(handoff.GetProperty("generation").GetUInt64() >
                        previous.GetProperty("generation").GetUInt64());
                }
                else
                {
                    Assert.Equal("ExcessStrain", status);
                    Assert.Equal(status, handoff.GetProperty("refusal").GetString());
                    Assert.Equal("VisibleMaterialStrain", proof.GetProperty("rejectedGate").GetProperty("field").GetString());
                    Assert.True(proof.GetProperty("rejectedGate").GetProperty("ordinal").GetInt32() >= 0);
                    Assert.False(handoff.GetProperty("handoffUsedFittedFallback").GetBoolean());
                    Assert.True(handoff.GetProperty("handoffPreservedSurface").GetBoolean());
                    Assert.Equal(previous.GetProperty("generation").GetUInt64(),
                        handoff.GetProperty("generation").GetUInt64());
                    Assert.Equal(previous.GetProperty("publishedSurfaceDigest").GetString(),
                        handoff.GetProperty("publishedSurfaceDigest").GetString());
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
        var result = receipt.RootElement.GetProperty("result");
        var probes = result.GetProperty("clothProbes");
        Assert.True(probes.GetProperty("adapter").GetBoolean());
        Assert.True(probes.GetProperty("costTool").GetBoolean());
        Assert.True(result.GetProperty("fallbackHostProbes").GetBoolean());
        var frame = Assert.Single(result.GetProperty("observations").EnumerateArray(),
            row => row.GetProperty("control").GetString() == "mixed" && row.GetProperty("posedWearers").GetInt32() == 32 &&
                row.GetProperty("rateHz").GetInt32() == 60 && row.GetProperty("phase").GetString() == "steady");
        var native = frame.GetProperty("nativeWork");
        Assert.True(native.GetProperty("nativeClothMaterialScopes").GetUInt64() > 0);
        Assert.True(native.GetProperty("nativeClothContactScopes").GetUInt64() > 0);
        var vendor = native.GetProperty("vendorClothPhases");
        Assert.True(vendor.GetProperty("collisionScopes").GetUInt64() > 0);
        Assert.True(vendor.GetProperty("solveScopes").GetUInt64() > 0);
        Assert.Equal(JsonValueKind.Null, vendor.GetProperty("workerSolveCpuNanoseconds").ValueKind);
        var window = frame.GetProperty("window");
        Assert.Equal(JsonValueKind.Null, window.GetProperty("start").ValueKind);
        Assert.Equal(JsonValueKind.Null, window.GetProperty("end").ValueKind);
        Assert.Equal(JsonValueKind.Null, window.GetProperty("callerCpuNanoseconds").ValueKind);
        Assert.Equal(JsonValueKind.Null, window.GetProperty("callerManagedBytes").ValueKind);
        Assert.Equal(JsonValueKind.Null, window.GetProperty("processManagedBytes").ValueKind);
        var totals = frame.GetProperty("phaseTotals").EnumerateArray().ToArray();
        Assert.Equal(new[] { "contact", "draw", "material", "surface", "transport", "unattributed" },
            totals.Where(total => total.GetProperty("switchCount").GetUInt64() > 0)
                .Select(total => total.GetProperty("phase").GetString()).Order());
        Assert.All(totals, total => Assert.Equal(JsonValueKind.Null, total.GetProperty("exclusiveWallTicks").ValueKind));

        var fallback = Assert.Single(receipt.RootElement.GetProperty("result").GetProperty("observations").EnumerateArray(),
            row => row.GetProperty("control").GetString() == "full-fallback" &&
                row.GetProperty("posedWearers").GetInt32() == 32 && row.GetProperty("rateHz").GetInt32() == 60 &&
                row.GetProperty("phase").GetString() == "steady");
        var phases = fallback.GetProperty("phaseTotals").EnumerateArray()
            .Where(total => total.GetProperty("switchCount").GetUInt64() > 0)
            .Select(total => total.GetProperty("phase").GetString()).Order();
        Assert.Equal(new[] { "contact", "draw", "material", "surface" }, phases);
        var fallbackWork = fallback.GetProperty("nativeWork");
        Assert.Equal(0ul, fallbackWork.GetProperty("updates").GetUInt64());
        Assert.Equal(0ul, fallbackWork.GetProperty("joltAllocations").GetUInt64());
        Assert.Equal(JsonValueKind.Null, fallbackWork.GetProperty("workerCpuNanoseconds").ValueKind);
    }

}
