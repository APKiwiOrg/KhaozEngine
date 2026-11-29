using System;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using JoltSpike.Cost;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt.Cost;

public sealed class CostAttributionTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("off-binary-as-on")]
    [InlineData("on-binary-as-off")]
    [InlineData("artifact")]
    [InlineData("head")]
    [InlineData("binary-sha")]
    [InlineData("binary-debug")]
    [InlineData("binary-database")]
    [InlineData("wrong-probe-mode")]
    [InlineData("runner")]
    [InlineData("dispatch-missing")]
    [InlineData("dispatch-mode")]
    public void MeasurementBindsActualFlagsToTheDispatchedArtifact(string? difference)
    {
        string sha = new('a', 40);
        string hash = new('b', 64);
        string flagsHash = new('c', 64);
        var runner = new CostRunner("101", "1", "cost", "host");
        string mode = difference == "on-binary-as-off" ? "off" : "on";
        var request = new CostRequest(sha, "physics", "linux-x64", mode, "120", hash, flagsHash, hash, runner);
        var audit = new CostBuildAudit(sha, "linux-x64", hash, flagsHash, mode, "SSE2", "precise/no-contraction", runner);
        var inputs = request.Inputs().ToDictionary();
        if (difference == "dispatch-missing")
            inputs.Remove("cost_host");
        if (difference == "dispatch-mode")
            inputs["cost_determinism"] = "off";
        if (difference == "head")
            audit = audit with { Sha = new('f', 40) };
        if (difference == "runner")
            audit = audit with { Runner = runner with { Name = "different" } };

        uint binary = difference == "off-binary-as-on" ? CostBuildAudit.FpPrecise | CostBuildAudit.Sse2 :
            CostBuildAudit.FpPrecise | CostBuildAudit.Sse2 | CostBuildAudit.Deterministic;
        if (difference != "binary-debug")
            binary |= CostBuildAudit.Release;
        if (difference == "wrong-probe-mode")
            binary |= CostBuildAudit.Probes;
        string compiledDatabase = difference == "binary-database" ? new('d', 64) : flagsHash;
        string actual = difference == "artifact" ? flagsHash : hash;
        string binarySha = difference == "binary-sha" ? new('e', 40) : sha;
        JsonElement dispatch = JsonSerializer.SerializeToElement(inputs);
        if (difference is null)
            CostAdmission.Validate(request, audit, binary, binarySha, compiledDatabase, actual, sha, dispatch);
        else
            Assert.Throws<InvalidOperationException>(() => CostAdmission.Validate(request, audit, binary, binarySha, compiledDatabase, actual, sha, dispatch));
    }

    [Fact]
    public void LogicalCommandDigestDistinguishesVelocityComponents()
    {
        using var opening = new PhysicsInputLedger();
        using var repeat = new PhysicsInputLedger();
        using var next = new PhysicsInputLedger();
        opening.Record("velocity", new Vector3(1, 2, 3));
        repeat.Record("velocity", new Vector3(1, 2, 3));
        next.Record("velocity", new Vector3(1, 2, 4));
        Assert.Equal(opening.Finish(), repeat.Finish());
        Assert.NotEqual(opening.Finish(), next.Finish());
    }

    [Theory]
    [InlineData(144)]
    [InlineData(60)]
    public void ArchivedScheduleRetainsFourSecondHoldAndRunsAllWindows(int rate)
    {
        var recipe = ClothCostRecipe.Read(CostFixtures.PathFor("wearer-32.json"));
        var schedule = ClothCostSchedule.Archived(recipe, rate);
        Assert.Equal(4 * rate, schedule.HoldFrames);
        Assert.Equal(recipe.SettleFrames + recipe.WarmFrames + 1, schedule.FirstObservedFrame);
        Assert.Equal(0, schedule.PoseSeconds(schedule.HoldFrames));
        Assert.True(schedule.PoseSeconds(schedule.HoldFrames + 1) > 0);
        Assert.Equal(recipe.ReferenceFrames, schedule.ObservedFrames);
        Assert.Equal(new[] { 1, 2, 4, 8, 16, 32 }, ClothCostSchedule.WearerCounts(recipe.WearerCeiling));
    }

    [Fact]
    public void RealReceiptSmokeUsesPairedPhysicsAndVisibleClothWithoutClocks()
    {
        using var physics = Run("physics");
        var result = physics.RootElement.GetProperty("result");
        Assert.True(result.GetProperty("matched").GetBoolean());
        var observations = result.GetProperty("observations").EnumerateArray().ToArray();
        Assert.Equal(4, observations.Length);
        foreach (var pair in observations.GroupBy(row => row.GetProperty("case").GetString()))
        {
            Assert.Equal(2, pair.Count());
            Assert.Single(pair.Select(row => row.GetProperty("digest").GetString()).Distinct());
            Assert.All(pair, row =>
            {
                Assert.True(row.GetProperty("commands").GetInt32() > 0);
                Assert.True(row.GetProperty("steps").GetInt32() > 0);
                Assert.True(row.GetProperty("queries").GetInt32() > 0);
                Assert.True(row.GetProperty("copiedResults").GetInt32() > 0);
                Assert.True(row.GetProperty("orderedResults").GetInt32() > 0);
            });
        }

        var native = result.GetProperty("nativeWork").EnumerateArray().ToArray();
        Assert.Equal(2, native.Length);
        Assert.All(native, record =>
        {
            var counts = record.GetProperty("counters");
            Assert.True(counts.GetProperty("updates").GetUInt64() > 0);
            Assert.True(counts.GetProperty("captures").GetUInt64() > 0);
            Assert.True(counts.GetProperty("abiCopies").GetUInt64() > 0);
            Assert.True(counts.GetProperty("publishes").GetUInt64() > 0);
            Assert.Equal(0ul, counts.GetProperty("updateNanoseconds").GetUInt64());
            Assert.Equal(JsonValueKind.Null, counts.GetProperty("workerCpuNanoseconds").ValueKind);
        });

        using var cloth = Run("cloth");
        var payload = cloth.RootElement.GetProperty("result");
        Assert.False(payload.GetProperty("wholeWindowAvailable").GetBoolean());
        Assert.NotEmpty(payload.GetProperty("unavailablePhases").EnumerateArray().ToArray());
        var rows = payload.GetProperty("observations").EnumerateArray().ToArray();
        foreach (var window in rows.Where(row => row.GetProperty("control").GetString() != "single-cape")
            .GroupBy(row => (row.GetProperty("rateHz").GetInt32(), row.GetProperty("posedWearers").GetInt32(), row.GetProperty("phase").GetString())))
        {
            Assert.Equal(new[] { "body-only", "full-fallback", "mixed" },
                window.Select(row => row.GetProperty("control").GetString()).Order().ToArray());
            Assert.Single(window.Select(row => row.GetProperty("digest").GetString()).Distinct());
        }
        var crowd = rows.Where(row => row.GetProperty("control").GetString() == "mixed" &&
            row.GetProperty("posedWearers").GetInt32() == 32).ToArray();
        Assert.NotEmpty(crowd);
        Assert.All(crowd, row =>
        {
            Assert.Equal(32, row.GetProperty("posedWearers").GetInt32());
            Assert.Equal(15, row.GetProperty("swingWearers").GetInt32());
            Assert.Equal(16, row.GetProperty("heldWearers").GetInt32());
            Assert.Equal(32 * 4 * 3, row.GetProperty("lowerTailJoints").GetInt32());
            Assert.True(row.GetProperty("nominalFaces").GetInt32() > 0);
            Assert.True(row.GetProperty("detailedVertices").GetInt32() > 0);
        });
        var handoffs = crowd.Where(row => row.GetProperty("phase").GetString() == "handoff").ToArray();
        Assert.Equal(2, handoffs.Length);
        Assert.All(handoffs, row =>
        {
            Assert.True(row.GetProperty("handoffUsedFittedFallback").GetBoolean());
            var status = row.GetProperty("displayProof").GetProperty("status").GetString();
            if (status != "None")
                Assert.True(row.GetProperty("handoffPreservedSurface").GetBoolean());
        });
        Assert.Contains(crowd, row => row.GetProperty("nativeWork").GetProperty("updates").GetUInt64() > 0);
        Assert.Contains(crowd, row => row.GetProperty("displayProof").ValueKind == JsonValueKind.Object &&
            row.GetProperty("displayProof").GetProperty("status").GetString() == "None");
        static JsonDocument Run(string workload)
        {
            var receipt = JsonDocument.Parse(CostSmokeReceipts.Read(workload));
            Assert.Equal(JsonValueKind.Null, receipt.RootElement.GetProperty("clockFrequencyHz").ValueKind);
            Assert.Equal(0, receipt.RootElement.GetProperty("result").GetProperty("samples").GetArrayLength());
            return receipt;
        }
    }
}
