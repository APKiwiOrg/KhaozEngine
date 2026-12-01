using System;
using KhaozEngine.Gpu.TestKit;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed class VulkanSuiteSelectionTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("control")]
    [InlineData("candidate")]
    public void SelectionPreservesAnExplicitImplementation(string? value)
        => Assert.Equal(value, VulkanTestProvider.Parse(value));

    [Fact]
    public void SelectionRejectsAnUnknownImplementation()
    {
        var error = Assert.Throws<ArgumentOutOfRangeException>(() => VulkanTestProvider.Parse("both"));
        Assert.Equal("both", error.ActualValue);
    }

    [VulkanSuiteFact]
    public void HeadlessContextUsesTheSelectedImplementationWithValidation()
    {
        VulkanTestProvider.Register();
        var proof = VulkanSuiteObservation.Read();
        var expected = VulkanTestProvider.ExplicitMode == "candidate"
            ? ("CppVulkanProvider", "CppGpuDevice") : ("VulkanBackendProvider", "VulkanGpuDevice");
        Assert.Equal(expected, (proof.Provider, proof.Device));
        Assert.True(proof.Armed);
        Assert.True(proof.CompletionFences);
        Assert.Equal(0u, proof.Errors);
    }
}

internal sealed class VulkanSuiteFactAttribute : FactAttribute
{
    public VulkanSuiteFactAttribute()
    {
        if (string.IsNullOrEmpty(VulkanSuiteObservation.EvidenceDirectory)) Skip = "Vulkan suite evidence is disabled.";
    }
}
