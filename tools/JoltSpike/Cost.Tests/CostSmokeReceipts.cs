using System;
using System.IO;
using JoltSpike.Cost;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt.Cost;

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
            return File.ReadAllText(path);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
