using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace JoltSpike.Cost;

internal static class PhysicsCostBundle
{
    private static readonly string[] Backends = ["Bepu", "Jolt"];

    internal static void Combine(string scoring, string attribution, string output, string? fixturePath = null)
    {
        string fixture = fixturePath ?? CostFixtures.PathFor("physics-ticks.json");
        byte[] source = File.ReadAllBytes(fixture);
        var recipe = PhysicsCostRecipe.Read(source);
        string fixtureHash = Convert.ToHexStringLower(SHA256.HashData(source));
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

        ValidateSchedule(a, "scoringSamples", recipe, fixtureHash);
        ValidateSchedule(b, "attributionSamples", recipe, fixtureHash);

        using var destination = File.Create(output);
        JsonSerializer.Serialize(destination, new
        {
            schema = "khaozengine.jolt.physics-cost-pair.v1",
            scoreEligible = a.Request.GetProperty("determinism").GetString() == "on",
            scoring = score.RootElement,
            attribution = detail.RootElement,
        }, CostFixtures.Json);
    }

    private static void ValidateSchedule(PassReceipt pass, string sampleProperty, PhysicsCostRecipe recipe, string fixtureHash)
    {
        if (pass.Request.GetProperty("fixtureHash").GetString() != fixtureHash ||
            pass.Count is < 1 or > 600 ||
            !int.TryParse(pass.Request.GetProperty("count").GetString(), NumberStyles.None,
                CultureInfo.InvariantCulture, out int approved) || approved != pass.Count)
            throw new InvalidDataException("The receipt does not match the approved physics fixture and sample count.");

        var observations = pass.Result.GetProperty("observations");
        if (observations.GetArrayLength() != recipe.Cases.Length * Backends.Length)
            throw new InvalidDataException("The receipt does not include every physics case and backend.");
        int row = 0;
        foreach (string @case in recipe.Cases)
            foreach (string backend in Backends)
            {
                var observation = observations[row++];
                if (!Matches(observation, "case", @case) || !Matches(observation, "backend", backend))
                    throw new InvalidDataException("The receipt does not include the approved physics case and backend order.");
            }

        var samples = pass.Result.GetProperty(sampleProperty);
        if (samples.GetArrayLength() != row * pass.Count)
            throw new InvalidDataException("The receipt does not include every approved physics tick.");

        int index = 0;
        foreach (string @case in recipe.Cases)
            for (int offset = 0; offset < pass.Count; offset++)
                for (int ordinal = 0; ordinal < Backends.Length; ordinal++)
                {
                    string backend = Backends[(offset + ordinal) % Backends.Length];
                    var sample = samples[index++];
                    if (!Matches(sample, "case", @case) || !Matches(sample, "backend", backend) ||
                        !sample.TryGetProperty("tick", out var tick) || tick.ValueKind != JsonValueKind.Number ||
                        !tick.TryGetInt32(out int actual) || actual != recipe.WarmTicks + offset)
                        throw new InvalidDataException("The receipt repeats, omits or reorders an approved physics tick.");
                }
    }

    private static bool Matches(JsonElement row, string key, string expected) =>
        row.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String && value.ValueEquals(expected);

    private sealed record PassReceipt(JsonElement Request, JsonElement Result, int Count);

    private static PassReceipt Read(JsonElement receipt, string pass)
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
        return new(request, result, approval.GetProperty("samples").GetInt32());
    }

    private static bool Equal(JsonElement left, JsonElement right, string key) =>
        JsonElement.DeepEquals(left.GetProperty(key), right.GetProperty(key));
}
