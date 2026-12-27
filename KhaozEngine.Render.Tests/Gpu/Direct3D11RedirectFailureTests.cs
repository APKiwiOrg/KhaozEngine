using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
public sealed class Direct3D11RedirectFailureTests
{
    [Theory]
    [InlineData(null, GpuBackendKind.Direct3D11)]
    [InlineData("d3d11-native", GpuBackendKind.Direct3D11Native)]
    public void DriverRefusalKeepsItsReasonAndIdentifiesTheAdapterAndRetiredChoice(
        string? token, GpuBackendKind requested)
    {
        const string adapter = "Example graphics card";
        using var provider = new BackendProviderScope(GpuBackendKind.VulkanNative,
            new FakeBackendProvider(GpuBackendKind.VulkanNative)
            {
                CreationThrows = new VulkanBackendCreationStateException(
                    VulkanBackendCreationRefusal.DriverTooOld, "Vulkan startup refused.")
                {
                    CandidateNames = [adapter],
                },
            });
        GpuBackendSelection selection = GpuBackendSelector.Resolve(token, OSPlatformKind.Windows, requested);

        var failure = Assert.Throws<VulkanBackendCreationStateException>(() => GpuDeviceContext.CreateHeadless(selection));

        Assert.Equal(VulkanBackendCreationRefusal.DriverTooOld, failure.Reason);
        Assert.Equal(new[] { adapter }, failure.CandidateNames);
        Assert.Equal(requested, failure.RequestedBackend);
    }
}
