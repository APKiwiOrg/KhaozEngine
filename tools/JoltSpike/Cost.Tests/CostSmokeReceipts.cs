using System;
using System.IO;
using JoltSpike.Cost;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt.Cost;

[CollectionDefinition(JoltCostProbeCollection.Name, DisableParallelization = true)]
public sealed class JoltCostProbeCollection
{
    public const string Name = "Jolt cost probes";
}

internal static class CostSmokeReceipts
{
    private static readonly Lazy<string> Physics = new(() => Run("physics", "physics-ticks.json"));
    private static readonly Lazy<string> Cloth = new(() => Run("cloth", "wearer-32.json"));

    internal static string Read(string workload) => workload == "physics" ? Physics.Value : Cloth.Value;

    private static string Run(string workload, string fixture)
    {
        string path = Path.GetTempFileName();
        try
        {
            Assert.Equal(0, Program.Main(["--mode", "smoke", "--workload", workload, "--fixture",
                CostFixtures.PathFor(fixture), "--output", path]));
            string receipt = File.ReadAllText(path);
            if (workload == "cloth" && Environment.GetEnvironmentVariable("KE_JOLT_CLOTH_CONTROL_RECEIPT") is { Length: > 0 } output)
                File.WriteAllText(output, receipt);
            return receipt;
        }
        finally
        {
            File.Delete(path);
        }
    }
}
