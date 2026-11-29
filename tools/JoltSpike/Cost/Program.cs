using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using KhaozEngine.Native.Interop;

namespace JoltSpike.Cost;

internal static class Program
{
    internal static int Main(string[] args)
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
                result = new { summary.Matched, summary.Observations, summary.ColdCook, summary.FirstUse, summary.NativeWork, summary.Samples, pairs };
            }
            else
            {
                var recipe = ClothCostRecipe.Read(fixture);
                var summary = WearableCost.Run(recipe, []);
                result = new { summary.WholeWindowAvailable, summary.Observations, summary.Samples,
                    summary.ReferenceMesh, summary.ReferenceDetailedVertices, summary.UnavailablePhases,
                    summary.ArchivedSchedules, summary.WearerSearch };
            }

            using var receipt = File.Create(output);
            JsonSerializer.Serialize(receipt, new
            {
                schema = "khaozengine.jolt.cost.v1",
                mode,
                workload,
                host,
                binaryFlags = KhaozNative.khaoz_physics_cost_flags(),
                approval,
                scoreEligible = approval?.Build.Determinism == "on" && workload == "physics",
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
        if (host.Rid is not ("osx-arm64" or "linux-x64") ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME") != "workflow_dispatch" ||
            Environment.GetEnvironmentVariable("GITHUB_REPOSITORY") != "APKiwiOrg/KhaozEngine" ||
            Environment.GetEnvironmentVariable("GITHUB_WORKFLOW_REF")?.StartsWith(
                "APKiwiOrg/KhaozEngine/.github/workflows/m3-jolt-spike.yml@", StringComparison.Ordinal) != true)
            throw new InvalidOperationException("Measurement requires an approved hosted workflow dispatch.");
        var request = new CostRequest(Take(options, "--approved-sha"), workload, Take(options, "--host"),
            Take(options, "--determinism"), Take(options, "--samples"), CostAdmission.HashFile(fixture),
            Take(options, "--audit-sha256"), Take(options, "--native-sha256"), CostRunner.Hosted());
        if (request.Rid != host.Rid)
            throw new InvalidOperationException("The approved host differs from the runtime.");
        string nativeName = host.Rid == "osx-arm64" ? "libkhaoz_native.dylib" : "libkhaoz_native.so";
        string nativePath = Path.Combine(AppContext.BaseDirectory, "runtimes", host.Rid, "native", nativeName);
        return CostAdmission.Read(request, Take(options, "--build-audit"), nativePath);
#endif
    }

    private static CostComparison[] ComparePhysics(PhysicsCostSummary summary, CostHost host, CostApproval approval) =>
        summary.Observations.Where(row => row.Backend == "Bepu").Select(row =>
        {
            var identity = new CostIdentity(row.Case, row.Digest, CostFixtures.Digest(host),
                CostFixtures.Digest(approval.Build));
            var candidateRow = summary.Observations.Single(observation =>
                observation.Case == row.Case && observation.Backend == "Jolt");
            var candidateIdentity = identity with { Digest = candidateRow.Digest };
            long[] baseline = GetTimes("Bepu");
            long[] candidate = GetTimes("Jolt");
            return new CostComparison(identity, CostSamples.Compare(identity, baseline, candidateIdentity, candidate));

            long[] GetTimes(string backend) => summary.Samples.Where(sample => sample.Case == row.Case && sample.Backend == backend)
                .Select(sample => sample.Cost.WallTicks).ToArray();
        }).ToArray();

    private sealed record CostComparison(CostIdentity Identity, PairedCost Ratios);
    private sealed record CostHost(string Rid, string Os, string Architecture, string Runtime, int LogicalProcessors,
        string Configuration, string JoltWorkers)
    {
        internal static CostHost Current() => new(RuntimeInformation.RuntimeIdentifier, RuntimeInformation.OSDescription,
            RuntimeInformation.ProcessArchitecture.ToString(), RuntimeInformation.FrameworkDescription,
            Environment.ProcessorCount,
#if DEBUG
            "Debug",
#else
            "Release",
#endif
            "bounded (caller plus up to three workers)");
    }
}
