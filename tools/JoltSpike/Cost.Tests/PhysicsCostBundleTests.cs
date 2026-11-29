using System.IO;
using System.Linq;
using System.Text.Json;
using JoltSpike.Cost;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt.Cost;

public sealed class PhysicsCostBundleTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CombineRequiresEveryApprovedCaseBackendAndTick(bool duplicateFirstTick)
    {
        var fixture = CostFixtures.PathFor("physics-ticks.json");
        var recipe = PhysicsCostRecipe.Read(fixture);
        string directory = Directory.CreateTempSubdirectory("khaoz-cost-pair-").FullName;
        try
        {
            string scoring = Path.Combine(directory, "score.json");
            string attribution = Path.Combine(directory, "attribution.json");
            string output = Path.Combine(directory, "combined.json");
            Write(scoring, false);
            Write(attribution, true);

            if (duplicateFirstTick)
            {
                Assert.Throws<InvalidDataException>(() => PhysicsCostBundle.Combine(scoring, attribution, output));
                Assert.False(File.Exists(output));
            }
            else
            {
                PhysicsCostBundle.Combine(scoring, attribution, output);
                using var receipt = JsonDocument.Parse(File.ReadAllBytes(output));
                Assert.True(receipt.RootElement.GetProperty("scoreEligible").GetBoolean());
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        void Write(string path, bool probes)
        {
            const int samples = 2;
            string pass = probes ? "attribution" : "scoring";
            var observations = recipe.Cases.SelectMany(kind => new[] { "Bepu", "Jolt" }.Select(backend =>
                new WorkObservation(kind, backend, new string('a', 64), 1, 1, 1, 1, 1))).ToArray();
            var rows = recipe.Cases.SelectMany(kind => Enumerable.Range(0, samples).SelectMany(offset =>
                (offset == 0 ? new[] { "Bepu", "Jolt" } : ["Jolt", "Bepu"]).Select(backend =>
                    new Sample(kind, backend, recipe.WarmTicks + (duplicateFirstTick ? 0 : offset))))).ToArray();
            var request = new CostRequest(new string('a', 40), "physics", "osx-arm64", "on", "2",
                CostAdmission.HashFile(fixture), new string('a', 64), new string(probes ? 'a' : 'b', 64),
                new("1", "1", "cost", "fixture"), pass);
            var build = new CostBuildAudit(request.Sha, request.Rid, request.ArtifactHash, new string('c', 64),
                "on", "NEON", "precise/no-contraction", request.Runner, probes);
            var envelope = new
            {
                schema = "khaozengine.jolt.cost.v1", mode = "measure", workload = "physics", host = "fixture",
                managedProbes = probes, binaryFlags = build.ExpectedFlags(), clockFrequencyHz = 1,
                approval = new CostApproval(request, build, samples),
                result = new { matched = true, observations, scoringSamples = probes ? [] : rows,
                    attributionSamples = probes ? rows : [] }
            };
            File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(envelope, CostFixtures.Json));
        }
    }

    private readonly record struct Sample(string Case, string Backend, int Tick);
}
