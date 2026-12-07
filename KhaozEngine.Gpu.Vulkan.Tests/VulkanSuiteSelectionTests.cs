using System;
using System.Buffers.Binary;
using System.Text.Json;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Tests.Gpu;
using Xunit;
using Xunit.Sdk;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

[Collection("Vulkan candidate")]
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

    [Fact]
    public void FailureBoundaryKeepsTheEscapingRefusalsOwner()
    {
        var exceptions = new ExceptionAggregator();
        exceptions.Run(() =>
        {
            try { RefuseOwner(71); }
            catch (GpuResourceOwnershipArgumentException) { }
            RefuseOwner(92);
        });
        using var evidence = JsonDocument.Parse(VulkanSuiteRefusals.Describe(exceptions.ToException())!);
        JsonElement refusal = Assert.Single(evidence.RootElement.EnumerateArray());
        Assert.Equal("92", refusal.GetProperty("identifiers").GetProperty("ExpectedOwner").GetString());
    }

    static void RefuseOwner(ulong owner)
        => throw new GpuResourceOwnershipArgumentException(GpuResourceOwnershipRefusal.DifferentDevice,
            "The resource belongs to another device.", "resource") { ExpectedOwner = owner };

    [VulkanSuiteFact]
    public void BundledGraphicsIsAdmittedWithTheAuditLoaderInstalled()
    {
        var program = GpuShaderBundle.FromAssembly(typeof(VulkanSuiteSelectionTests).Assembly).Get("draw-uniform");
        Assert.Equal(0x07230203u, BinaryPrimitives.ReadUInt32LittleEndian(program.Vertex.Spirv.Span));
        Assert.Equal(0x07230203u, BinaryPrimitives.ReadUInt32LittleEndian(program.Fragment.Spirv.Span));

        VulkanTestProvider.Register();
        using var context = GpuDeviceContext.CreateHeadless(GpuBackendKind.VulkanNative);
        using IGpuShaderSet shaders = context.GpuDevice.Factory.CreateShaders(program);
        Assert.Same(program, Assert.IsAssignableFrom<IGpuShaderSetProgram>(shaders).Program);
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
