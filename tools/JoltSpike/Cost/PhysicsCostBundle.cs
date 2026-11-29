using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace JoltSpike.Cost;

internal static class PhysicsCostBundle
{
    internal static void Combine(string scoring, string attribution, string output)
    {
        using var score = JsonDocument.Parse(File.ReadAllBytes(scoring));
        using var detail = JsonDocument.Parse(File.ReadAllBytes(attribution));
        var a = Read(score.RootElement, "scoring");
        var b = Read(detail.RootElement, "attribution");
        string[] caseIdentity = ["sha", "workload", "rid", "determinism", "count", "fixtureHash", "runner"];
        if (!Equal(score.RootElement, detail.RootElement, "host") ||
            !Equal(score.RootElement, detail.RootElement, "clockFrequencyHz") ||
            !caseIdentity.All(key => Equal(a.Request, b.Request, key)) ||
            !Equal(a.Result, b.Result, "observations") ||
            a.Result.GetProperty("attributionSamples").GetArrayLength() != 0 ||
            b.Result.GetProperty("scoringSamples").GetArrayLength() != 0)
            throw new InvalidDataException("Scoring and attribution receipts differ in workload or probe profile.");

        var scored = a.Result.GetProperty("scoringSamples");
        var measured = b.Result.GetProperty("attributionSamples");
        int rows = a.Result.GetProperty("observations").GetArrayLength();
        int count = score.RootElement.GetProperty("approval").GetProperty("samples").GetInt32();
        if (rows == 0 || count is < 1 or > 600 || scored.GetArrayLength() != rows * count ||
            measured.GetArrayLength() != rows * count)
            throw new InvalidDataException("Both passes must include every approved tick.");
        string[] sampleIdentity = ["case", "backend", "tick"];
        foreach (var pair in scored.EnumerateArray().Zip(measured.EnumerateArray()))
            if (!sampleIdentity.All(key => Equal(pair.First, pair.Second, key)))
                throw new InvalidDataException("Scored and attributed ticks are not paired.");

        using var destination = File.Create(output);
        JsonSerializer.Serialize(destination, new
        {
            schema = "khaozengine.jolt.physics-cost-pair.v1",
            scoreEligible = a.Request.GetProperty("determinism").GetString() == "on",
            scoring = score.RootElement,
            attribution = detail.RootElement,
        }, CostFixtures.Json);
    }

    private static (JsonElement Request, JsonElement Result) Read(JsonElement receipt, string pass)
    {
        var approval = receipt.GetProperty("approval");
        var request = approval.GetProperty("request");
        var result = receipt.GetProperty("result");
        bool instrumented = pass == "attribution";
        uint flags = receipt.GetProperty("binaryFlags").GetUInt32();
        if (receipt.GetProperty("schema").GetString() != "khaozengine.jolt.cost.v1" ||
            receipt.GetProperty("mode").GetString() != "measure" ||
            receipt.GetProperty("workload").GetString() != "physics" ||
            request.GetProperty("pass").GetString() != pass || !result.GetProperty("matched").GetBoolean() ||
            approval.GetProperty("build").GetProperty("instrumented").GetBoolean() != instrumented ||
            receipt.GetProperty("managedProbes").GetBoolean() != instrumented ||
            (flags & CostBuildAudit.Release) == 0 || ((flags & CostBuildAudit.Probes) != 0) != instrumented)
            throw new InvalidDataException("The supplied receipt does not carry the required cost pass.");
        return (request, result);
    }

    private static bool Equal(JsonElement left, JsonElement right, string key) =>
        JsonElement.DeepEquals(left.GetProperty(key), right.GetProperty(key));
}
