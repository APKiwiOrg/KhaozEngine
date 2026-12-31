using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using KhaozEngine.Locomotion;
using Xunit;
using static KhaozEngine.Tests.Locomotion.Contacts.SupportGateCostTests;

namespace KhaozEngine.Tests.Locomotion.Contacts;

public class SupportCostHostedBaselineTests
{
    [Theory]
    [InlineData(200, 0.5, 25, 100, 500, 250, 500, 2000, 250)]
    [InlineData(800, 2, 100, 400, 2000, 1000, 2000, 8000, 1000)]
    public void HostedNormalizationScalesFasterAndSlowerHosts(double hostedLegacy, double expectedScale,
        double ordinaryFind, double ordinarySubstep, double ordinaryTick, double denseFind,
        double denseSubstep, double denseTick, double relativeTick)
    {
        // The flat box legacy tick is an outlier. The median over the other rows sets the scale.
        JsonObject hostedSection = HostedSection(hostedLegacy);
        hostedSection["Samples"]![0]!["WarmMicroseconds"] = 400 * 0.3;
        Assert.True(SupportCostVerdict.TryHostedScale(HostedSection(400, true), hostedSection, out HostedScale hostScale));
        Assert.Equal(new HostedScale(expectedScale, HostedRows, expectedScale, expectedScale), hostScale);
        double scale = hostScale.K;
        foreach (var row in new[] { ("Find", false, ordinaryFind), ("GroundSubstep", false, ordinarySubstep),
            ("DryTick", false, ordinaryTick), ("Find", true, denseFind),
            ("GroundSubstep", true, denseSubstep), ("DryTick", true, denseTick) })
        {
            SupportCostSample candidate = Synthetic(row.Item1, row.Item3) with { WarmBytes = row.Item1 == "DryTick" ? 208 : 0 };
            SupportCostSample legacy = Synthetic("LegacyTick", 10000);
            Assert.Equal(SupportCostGate.Pass, SupportCostVerdict.Evaluate(candidate, legacy, row.Item2, scale));
            Assert.Equal(SupportCostGate.Reject, SupportCostVerdict.Evaluate(candidate with { WarmMicroseconds = Math.BitIncrement(row.Item3) }, legacy, row.Item2, scale));
            Assert.Equal(SupportCostGate.Reject, SupportCostVerdict.Evaluate(candidate with { WarmBytes = candidate.WarmBytes + 1 }, legacy, row.Item2, scale));
        }
        SupportCostSample tick = Synthetic("DryTick", relativeTick);
        SupportCostSample hosted = Synthetic("LegacyTick", hostedLegacy);
        Assert.Equal(SupportCostGate.Pass, SupportCostVerdict.Evaluate(tick, hosted, false, scale));
        Assert.Equal(SupportCostGate.Reject, SupportCostVerdict.Evaluate(tick with { WarmMicroseconds = Math.BitIncrement(relativeTick) }, hosted, false, scale));
        Assert.Equal(SupportCostGate.Pass, SupportCostVerdict.Evaluate(tick with { Substeps = 4 }, hosted, false, scale));
        Assert.Equal(SupportCostGate.Pass, SupportCostVerdict.Evaluate(tick with { Operation = "ExplicitTick", WarmBytes = 624 }, hosted, false, scale, 624));
        Assert.Equal(SupportCostGate.Reject, SupportCostVerdict.Evaluate(tick with { Operation = "ExplicitTick", WarmBytes = 625 }, hosted, false, scale, 624));
    }

    [Theory]
    [InlineData("missing artifact")]
    [InlineData("missing hosted")]
    [InlineData("zero")]
    [InlineData("negative")]
    [InlineData("nan")]
    [InlineData("infinity")]
    [InlineData("hosted zero")]
    [InlineData("hosted negative")]
    [InlineData("hosted nan")]
    [InlineData("hosted infinity")]
    [InlineData("geometry")]
    [InlineData("cold geometry")]
    [InlineData("oracle")]
    [InlineData("refusal")]
    [InlineData("scale underflow")]
    [InlineData("scale overflow")]
    [InlineData("ceiling overflow")]
    [InlineData("missing row")]
    [InlineData("duplicate row")]
    [InlineData("missing scene")]
    [InlineData("mismatched scene")]
    [InlineData("mismatched tuning")]
    [InlineData("missing hardware")]
    [InlineData("wrong reference hardware")]
    [InlineData("missing architecture")]
    [InlineData("missing runtime")]
    [InlineData("missing OS")]
    [InlineData("tiered")]
    [InlineData("debug")]
    [InlineData("reference exit")]
    [InlineData("hosted exit")]
    public void InvalidHostedBaselineCannotPass(string fault)
    {
        JsonObject? reference = HostedSection(400, true);
        JsonObject? hosted = HostedSection(200);
        JsonNode baseline = reference["Samples"]![0]!;
        JsonNode row = hosted["Samples"]![0]!;
        switch (fault)
        {
            case "missing artifact": reference = null; break;
            case "missing hosted": hosted = null; break;
            case "zero": baseline["WarmMicroseconds"] = 0; break;
            case "negative": baseline["WarmMicroseconds"] = -1; break;
            case "nan": baseline["WarmMicroseconds"] = "NaN"; break;
            case "infinity": baseline["WarmMicroseconds"] = "Infinity"; break;
            case "hosted zero": row["WarmMicroseconds"] = 0; break;
            case "hosted negative": row["WarmMicroseconds"] = -1; break;
            case "hosted nan": row["WarmMicroseconds"] = "NaN"; break;
            case "hosted infinity": row["WarmMicroseconds"] = "Infinity"; break;
            case "geometry": row["GeometryPassed"] = false; break;
            case "cold geometry": row["ColdGeometryPassed"] = false; break;
            case "oracle": row["GeometryMatchesOracle"] = false; break;
            case "refusal": row["Refusal"] = true; break;
            case "scale underflow": SetTimes(reference, double.MaxValue); SetTimes(hosted, double.Epsilon); break;
            case "scale overflow": SetTimes(reference, double.Epsilon); SetTimes(hosted, double.MaxValue); break;
            case "ceiling overflow": SetTimes(reference, 1); SetTimes(hosted, double.MaxValue); break;
            case "missing row": hosted["Samples"] = new JsonArray(); break;
            case "duplicate row": hosted["Samples"]!.AsArray().Add(row.DeepClone()); break;
            case "missing scene": hosted["Scenes"] = new JsonObject(); break;
            case "mismatched scene": hosted["Scenes"]!["flat box"]!["Feet"]!["X"] = 1; break;
            case "mismatched tuning": hosted["Tuning"]!["Speed"] = 7; break;
            case "missing hardware": hosted.Remove("Hardware"); break;
            case "wrong reference hardware": reference["Hardware"] = "Other CPU"; break;
            case "missing architecture": hosted.Remove("Architecture"); break;
            case "missing runtime": hosted.Remove("Runtime"); break;
            case "missing OS": hosted.Remove("OperatingSystem"); break;
            case "tiered": hosted["TieredCompilation"] = "1"; break;
            case "debug": hosted["Compilation"] = "Debug"; break;
            case "reference exit": reference["ProcessExitStatus"] = 1; break;
            case "hosted exit": hosted["ProcessExitStatus"] = 1; break;
        }
        // Each section holds exactly the minimum row count, so one excluded row refuses the scale.
        Assert.False(SupportCostVerdict.TryHostedScale(reference, hosted, out HostedScale scale));
        Assert.Equal(default, scale);
    }

    static void SetTimes(JsonObject section, double time)
    {
        foreach (JsonNode? sample in section["Samples"]!.AsArray()) sample!["WarmMicroseconds"] = time;
    }

    [Theory]
    [InlineData("defaults", true)]
    [InlineData("controller", false)]
    [InlineData("foot radius", false)]
    [InlineData("water mode", false)]
    [InlineData("water launch", false)]
    [InlineData("commitment kind", false)]
    public void HostedNormalizationMatchesCommittedPhysicalInputs(string tuning, bool expected)
    {
        string path = Path.Combine(GitOutput("rev-parse --show-toplevel"), "docs", "verification", "2026-10-11-support-gates-cost.json");
        JsonObject? reference = SupportCostArtifact.ReadReference(path, "376971dda");
        Assert.NotNull(reference);
        JsonObject hosted = HostedSection(1);
        hosted["Samples"] = reference["Samples"]!.DeepClone();
        foreach (JsonNode? sample in hosted["Samples"]!.AsArray())
            if (sample!["WarmMicroseconds"] is JsonValue time && time.TryGetValue(out double microseconds))
                sample["WarmMicroseconds"] = microseconds / 2;
        var inputs = SupportGateCostScenes.Rows().Select(row => (SupportCostRow)row[0]).ToDictionary(row => row.Name);
        hosted["Scenes"] = JsonSerializer.SerializeToNode(inputs, HostedOptions);
        hosted["Tuning"] = JsonSerializer.SerializeToNode(SupportGateCostScenes.Tuning, HostedOptions);
        switch (tuning)
        {
            case "controller": hosted["Tuning"]!["Controller"] = (int)MovementControllerKind.Contact; break;
            case "foot radius": hosted["Tuning"]!["FootRadiusFraction"] = 0.75f; break;
            case "water mode": hosted["Tuning"]!["Water"]!["Mode"] = (int)WaterTraversalMode.WadeOnly; break;
            case "water launch": hosted["Tuning"]!["Water"]!["SurfaceJumpSpeed"] = 1f; break;
            case "commitment kind":
                hosted["Scenes"]!["flat box"]!["InputState"]!["Commitment"]!["Kind"] = (int)MovementCommitmentKind.Ground;
                break;
        }
        Assert.Equal(expected, SupportCostVerdict.TryHostedScale(reference, hosted, out HostedScale scale));
        Assert.Equal(expected ? 0.5 : 0, scale.K);
        if (expected) Assert.InRange(scale.Rows, SupportCostVerdict.MinimumCalibrationRows, int.MaxValue);
    }

    [Theory]
    [InlineData("Controller", "1")]
    [InlineData("FootRadiusFraction", "0.75")]
    [InlineData("Water", "{\"Mode\":2}")]
    public void HostedNormalizationDefaultsOnlyMissingNewBaselineFields(string field, string changedValue)
    {
        JsonObject baseline = HostedSection(400, true), hosted = HostedSection(200);
        baseline["Tuning"] = JsonSerializer.SerializeToNode(SupportGateCostScenes.Tuning, HostedOptions);
        hosted["Tuning"] = baseline["Tuning"]!.DeepClone();
        baseline["Tuning"]!.AsObject().Remove(field);
        JsonNode original = baseline.DeepClone();

        Assert.True(SupportCostVerdict.TryHostedScale(baseline, hosted, out HostedScale scale));
        Assert.Equal(0.5, scale.K);
        Assert.True(JsonNode.DeepEquals(original, baseline));

        hosted["Tuning"]![field] = JsonNode.Parse(changedValue);
        Assert.False(SupportCostVerdict.TryHostedScale(baseline, hosted, out scale));
        Assert.Equal(default, scale);

        baseline["Tuning"]![field] = hosted["Tuning"]![field]!.DeepClone();
        Assert.True(SupportCostVerdict.TryHostedScale(baseline, hosted, out scale));
        Assert.Equal(0.5, scale.K);
    }
}
