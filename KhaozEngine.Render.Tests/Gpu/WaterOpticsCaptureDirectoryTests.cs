using System.IO;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class WaterOpticsCaptureDirectoryTests
{
    [Fact]
    [Trait("Issue", "2109")]
    public void UnconfiguredCapturesOwnUniqueDirectoriesAndCleanUpTheirOwnEvidence()
    {
        using var first = new WaterOpticsCaptureDirectory("ke-water-proof-", configured: null);
        using var second = new WaterOpticsCaptureDirectory("ke-water-proof-", configured: "");
        Assert.NotEqual(first.Root, second.Root);
        var firstEvidence = Path.Combine(first.Root, "capture.json");
        var secondEvidence = Path.Combine(second.Root, "capture.json");
        File.WriteAllText(firstEvidence, "first");
        File.WriteAllText(secondEvidence, "second");
        first.Dispose();
        Assert.False(Directory.Exists(first.Root));
        Assert.Equal("second", File.ReadAllText(secondEvidence));
    }

    [Fact]
    [Trait("Issue", "2109")]
    public void ExplicitCaptureDirectoryKeepsItsEvidenceAfterFixtureDisposal()
    {
        using var caller = new WaterOpticsCaptureDirectory("ke-water-proof-", configured: null);
        string evidence = Path.Combine(caller.Root, "capture.json");
        using (var fixture = new WaterOpticsCaptureDirectory("ke-water-proof-", caller.Root))
            File.WriteAllText(Path.Combine(fixture.Root, "capture.json"), "keep");
        Assert.Equal("keep", File.ReadAllText(evidence));
    }
}
