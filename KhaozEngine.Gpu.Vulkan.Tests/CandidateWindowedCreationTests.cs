using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeFact]
    public void CandidateWindowedRefusalIdentifiesTheCocoaRouteAndMalformedPair()
    {
        var provider = KhaozEngineVulkan.CreateCandidate();
        var request = new GpuWindowedDeviceRequest(new(GpuWindowKind.Cocoa, 1), 320, 240, true);
        var cocoa = Assert.Throws<VulkanBackendCreationUnsupportedException>(() => provider.CreateForWindow(request));
        Assert.Equal(VulkanBackendCreationRefusal.CocoaSurfaceUnsupported, cocoa.Reason);
        Assert.Equal(GpuWindowKind.Cocoa, cocoa.WindowKind);
        Assert.Equal("MoltenVK", cocoa.RequiredTranslationLayer);
        Assert.Equal("VK_EXT_metal_surface", cocoa.RequiredExtension);

        var invalid = request with { Window = new(GpuWindowKind.Cocoa, 1, 2) };
        var pair = Assert.Throws<VulkanBackendCreationUnsupportedException>(() => provider.CreateForWindow(invalid));
        Assert.Equal(VulkanBackendCreationRefusal.InvalidWindowHandles, pair.Reason);
        Assert.Equal(GpuWindowKind.Cocoa, pair.WindowKind);
    }
}
