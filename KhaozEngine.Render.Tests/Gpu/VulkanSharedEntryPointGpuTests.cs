using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class VulkanSharedEntryPointGpuTests
{
    /// <summary>Regression: a destroyed device stayed the resolver of the entry points its instance shares.</summary>
    [GpuFact]
    public void ADestroyedDeviceLeavesTheSharedEntryPointsUnbound()
    {
        using GpuDeviceContext pin = GpuDeviceContext.CreateHeadless();
        if (pin.GpuDevice is not VulkanGpuDevice pinned)
            return;

        string name;
        using (GpuDeviceContext destroyed = GpuDeviceContext.CreateHeadless())
            name = destroyed.GpuDevice.Capabilities.DeviceName;

        Assert.False(pinned.EntryPointsBoundToADeviceForTests);
        using GpuDeviceContext next = GpuDeviceContext.CreateHeadless();
        Assert.Equal(name, next.GpuDevice.Capabilities.DeviceName);
        Assert.False(pinned.EntryPointsBoundToADeviceForTests);
    }
}
