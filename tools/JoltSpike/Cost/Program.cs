using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace JoltSpike.Cost;

internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            var options = Parse(args);
            string mode = Take(options, "--mode");
            string workload = Take(options, "--workload");
            string fixture = Take(options, "--fixture");
            string output = Take(options, "--output");
            if (mode is not ("smoke" or "measure") || workload is not ("physics" or "cloth"))
                throw new ArgumentException("Select smoke or measure and physics or cloth.");
            if (Path.GetFullPath(output) == Path.GetFullPath(fixture))
                throw new ArgumentException("The output and fixture must be different files.");

            var host = CostHost.Current();
            var approval = mode == "measure" ? Admit(options, workload, host, fixture) : null;
            if (options.Count != 0)
                throw new ArgumentException("Unknown options for the selected mode.");

            object result;
            if (workload == "physics")
            {
                var recipe = PhysicsCostRecipe.Read(fixture);
                var samples = new PhysicsTickSample[recipe.Cases.Length * 2 * (approval?.Samples ?? 0)];
                var summary = PhysicsTickCost.Run(recipe, samples);
                var pairs = approval is null ? [] : ComparePhysics(summary, host, approval);
                result = new { summary.Matched, summary.Observations, summary.ColdCook, summary.Samples, pairs };
            }
            else
            {
                var recipe = ClothCostRecipe.Read(fixture);
                var summary = WearableCost.Run(recipe, []);
                result = new { summary.WholeWindowAvailable, summary.Observations, summary.Samples,
                    summary.ReferenceMesh, summary.ReferenceDetailedVertices, summary.UnavailablePhases };
            }

            using var receipt = File.Create(output);
            JsonSerializer.Serialize(receipt, new
            {
                schema = "khaozengine.jolt.cost.v1",
                mode,
                workload,
                host,
                approval,
                scoreEligible = approval is { Determinism: "on" } && workload == "physics",
                clockFrequencyHz = approval is not null && workload == "physics" ? (long?)Stopwatch.Frequency : null,
                result,
            }, CostFixtures.Json);
            return 0;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or ArgumentException or
            InvalidOperationException or NotSupportedException or KeyNotFoundException)
        {
            Console.Error.WriteLine(error.Message);
            Console.Error.WriteLine("JoltSpike.Cost --mode smoke|measure --workload physics|cloth --fixture <packet> --output <receipt>");
            return 2;
        }
    }

    private static Dictionary<string, string> Parse(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        if (args.Length % 2 != 0)
            throw new ArgumentException("Every cost option needs a value.");
        for (int i = 0; i < args.Length; i += 2)
            if (!options.TryAdd(args[i], args[i + 1]))
                throw new ArgumentException("Cost options cannot be repeated.");
        return options;
    }

    private static string Take(Dictionary<string, string> options, string key) =>
        options.Remove(key, out string? value) && !string.IsNullOrWhiteSpace(value)
            ? value : throw new ArgumentException($"Missing {key}.");

    private static CostApproval Admit(Dictionary<string, string> options, string workload, CostHost host, string fixture)
    {
#if DEBUG
        throw new InvalidOperationException("Measurement requires a Release executable.");
#else
        var sha = Take(options, "--approved-sha");
        var approvedHost = Take(options, "--host");
        var determinism = Take(options, "--determinism");
        var requested = Take(options, "--samples");
        var nativeSha = Take(options, "--native-sha256");
        if (sha.Length != 40 || sha.Any(c => !char.IsAsciiHexDigitLower(c)) ||
            approvedHost != host.Rid || approvedHost is not ("osx-arm64" or "linux-x64") ||
            determinism is not ("on" or "off") ||
            !int.TryParse(requested, NumberStyles.None, CultureInfo.InvariantCulture, out int count) ||
            count is < 1 or > 600 ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME") != "workflow_dispatch" ||
            Environment.GetEnvironmentVariable("GITHUB_REPOSITORY") != "APKiwiOrg/KhaozEngine" ||
            Environment.GetEnvironmentVariable("GITHUB_WORKFLOW_REF")?.StartsWith(
                "APKiwiOrg/KhaozEngine/.github/workflows/m3-jolt-spike.yml@", StringComparison.Ordinal) != true)
            throw new InvalidOperationException("Measurement needs the approved hosted dispatch and an exact Release SHA, RID and sample count.");

        string eventPath = RequiredEnvironment("GITHUB_EVENT_PATH");
        string workspace = RequiredEnvironment("GITHUB_WORKSPACE");
        string detachedHead = File.ReadAllText(Path.Combine(workspace, ".git", "HEAD")).Trim();
        string fixtureHash = Sha256(fixture);
        string nativeName = approvedHost == "osx-arm64" ? "libkhaoz_native.dylib" : "libkhaoz_native.so";
        string nativePath = Path.Combine(AppContext.BaseDirectory, "runtimes", approvedHost, "native", nativeName);
        using var dispatch = JsonDocument.Parse(File.ReadAllBytes(eventPath));
        if (detachedHead != sha || Sha256(nativePath) != nativeSha ||
            !dispatch.RootElement.TryGetProperty("inputs", out JsonElement inputs) ||
            !Matches("cost_ref", sha) || !Matches("cost_workload", workload) || !Matches("cost_host", approvedHost) ||
            !Matches("cost_samples", requested) || !Matches("cost_determinism", determinism) ||
            !Matches("cost_fixture_sha256", fixtureHash) || !Matches("cost_native_sha256", nativeSha))
            throw new InvalidOperationException("The checkout, binaries or cost recipe do not match the approved dispatch.");

        return new(sha, count, determinism, nativeSha, fixtureHash, RequiredEnvironment("GITHUB_RUN_ID"),
            RequiredEnvironment("GITHUB_RUN_ATTEMPT"));

        bool Matches(string key, string value) => inputs.ValueKind == JsonValueKind.Object &&
            inputs.TryGetProperty(key, out var input) && input.ValueKind == JsonValueKind.String && input.ValueEquals(value);
#endif
    }

    private static string RequiredEnvironment(string name) => Environment.GetEnvironmentVariable(name)
        ?? throw new InvalidOperationException($"Missing {name}.");

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static CostComparison[] ComparePhysics(PhysicsCostSummary summary, CostHost host, CostApproval approval) =>
        summary.Observations.Where(row => row.Backend == "Bepu").Select(row =>
        {
            var identity = new CostIdentity(row.Case, row.Digest, CostFixtures.Digest(host),
                $"Release/{approval.Determinism}/{approval.NativeSha256}");
            long[] baseline = GetTimes("Bepu");
            long[] candidate = GetTimes("Jolt");
            return new CostComparison(identity, CostSamples.Compare(identity, baseline, identity, candidate));

            long[] GetTimes(string backend) => summary.Samples.Where(sample => sample.Case == row.Case && sample.Backend == backend)
                .Select(sample => sample.Cost.WallTicks).ToArray();
        }).ToArray();

    private sealed record CostComparison(CostIdentity Identity, PairedCost Ratios);
    private sealed record CostApproval(string Sha, int Samples, string Determinism, string NativeSha256, string FixtureSha256,
        string RunId, string RunAttempt);
    private sealed record CostHost(string Rid, string Os, string Architecture, string Runtime, int LogicalProcessors,
        string Configuration, string JoltWorkers, string JoltInstructionSet, string FloatingPointPolicy)
    {
        internal static CostHost Current() => new(RuntimeInformation.RuntimeIdentifier, RuntimeInformation.OSDescription,
            RuntimeInformation.ProcessArchitecture.ToString(), RuntimeInformation.FrameworkDescription,
            Environment.ProcessorCount,
#if DEBUG
            "Debug",
#else
            "Release",
#endif
            "bounded (caller plus up to three workers)",
            RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "NEON" : "SSE2",
            "precise, contraction disabled");
    }
}
