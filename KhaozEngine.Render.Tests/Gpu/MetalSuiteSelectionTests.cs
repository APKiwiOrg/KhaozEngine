using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
public sealed class MetalSuiteSelectionTests
{
    [Fact]
    public void RegistrationSelectsOnlyAnExplicitCandidate()
    {
        string? requested = Environment.GetEnvironmentVariable("KE_METAL_TEST_PROVIDER");
        IGpuBackendProvider provider = GpuBackendProviders.Require(GpuBackendKind.MetalNative);
        Assert.Equal(requested == "candidate" ? "CppMetalProvider" : "MetalBackendProvider", provider.GetType().Name);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("control", "control")]
    [InlineData("candidate", "candidate")]
    public void ProviderSelectionComesFromOneExplicitValue(string? input, string? expected)
        => Assert.Equal(expected, MetalTestProvider.Parse(input));

    [Fact]
    public void TestProcessCannotSelectBothProviders()
    {
        var refusal = Assert.Throws<ArgumentOutOfRangeException>(() => MetalTestProvider.Parse("both"));
        Assert.Equal(MetalTestProvider.Variable, refusal.ParamName);
    }

    [Theory]
    [InlineData("8", 8)]
    [InlineData("10", 10)]
    [InlineData("11", 11)]
    public void NativeIdentityPreservesTheAppleGpuFamily(string value, int expected)
    {
        var identity = CppMetalIdentity.ReadObservation(default, "MetalDeviceClass", "MTLDebugDevice");
        identity = CppMetalIdentity.ReadObservation(identity, "MetalDeviceAppleFamily", value);

        Assert.Equal("MTLDebugDevice", identity.DeviceClass);
        Assert.Equal(expected, identity.AppleFamily);
    }

    [GpuFact]
    public void SelectedMetalDeviceReportsImplementedCapabilities()
    {
        if (Environment.GetEnvironmentVariable("KE_GRAPHICS_BACKEND") != "metal-native") return;

        using var context = GpuDeviceContext.CreateHeadless(GpuBackendKind.MetalNative);
        IGpuDevice device = context.GpuDevice;
        bool candidate = Environment.GetEnvironmentVariable("KE_METAL_TEST_PROVIDER") == "candidate";
        Assert.Equal(candidate ? "CppMetalDevice" : "MetalGpuDevice", device.GetType().Name);
        Assert.Equal(GpuBackendKind.MetalNative, device.Backend);
        Assert.Null(device.SwapchainFramebuffer);
        Assert.False(string.IsNullOrWhiteSpace(device.Capabilities.DeviceName));
        if (!candidate) return;
        Assert.False(device.Capabilities.SupportsCompute);
        Assert.False(device.Capabilities.SupportsCompletionFences);
        Assert.False(device.Capabilities.SupportsTimestamps);
        Assert.False(device.Capabilities.SupportsShadowMaps);
        var native = Assert.IsType<CppMetalDevice>(device);
        Assert.Equal(0u, native.ReportedColorAttachments);
        Assert.Equal(0u, native.ReportedSampleMask);
        Assert.Equal(0, device.Capabilities.MaxColorAttachments);
        Assert.Equal(GpuSampleCounts.None, device.Capabilities.SupportedMsaaSampleCounts);
        Assert.Equal(0, device.Capabilities.MaxMsaaSampleCount);
        Assert.Equal(0, device.Capabilities.HighestSupportedMsaaSampleCountAtMost(4));
        Assert.False(device.Capabilities.SupportsMsaaSampleCount(1));
        Assert.Equal(0u, device.Capabilities.MaxRenderTexture2DDimension);
        Assert.Equal(0, device.Capabilities.MaxFragmentStorageBuffers);
        var attachments = device.Capabilities.GetAttachmentUsages(GpuPixelFormat.R8G8B8A8UNorm);
        Assert.NotNull(attachments);
        Assert.Empty(attachments);
    }
}
