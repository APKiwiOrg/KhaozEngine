using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("NativeDeviceLifecycle")]
public sealed class VulkanSharedEntryPointGpuTests
{
    [GpuFact(RequiresCompletionFences = true)]
    public void LateEntryPointLookupsSurviveDeviceReplacement()
    {
        var invalidLookups = VulkanTestProvider.ReadInvalidDeviceLookups;
        uint before = invalidLookups?.Invoke() ?? 0;

        using (GpuDeviceContext pin = GpuDeviceContext.CreateHeadless())
        {
            string name;
            using (GpuDeviceContext first = GpuDeviceContext.CreateHeadless())
            {
                name = first.GpuDevice.Capabilities.DeviceName;
                using var buffer = first.GpuDevice.Factory.CreateBuffer(new(16, GpuBufferUsage.Staging));
                Assert.Equal(16u, buffer.SizeInBytes);
            }

            CheckSharedBinding(pin.GpuDevice);
            using GpuDeviceContext next = GpuDeviceContext.CreateHeadless();
            Assert.Equal(name, next.GpuDevice.Capabilities.DeviceName);
            CopyAndRead(next.GpuDevice);
            CheckSharedBinding(pin.GpuDevice);
        }

        if (invalidLookups is not null)
        {
            Assert.False(VulkanTestProvider.HasAuditExport("vkCreateBuffer"));
            Assert.False(VulkanTestProvider.HasAuditExport("vkCmdCopyBuffer"));
            Assert.Equal(0u, invalidLookups() - before);
        }
    }

    static void CheckSharedBinding(IGpuDevice device)
    {
        if (device is VulkanGpuDevice managed)
            Assert.False(managed.EntryPointsBoundToADeviceForTests);
    }

    static void CopyAndRead(IGpuDevice device)
    {
        const uint value = 41;
        using var source = device.Factory.CreateBuffer(new(sizeof(uint), GpuBufferUsage.VertexBuffer));
        using var destination = device.Factory.CreateBuffer(new(sizeof(uint), GpuBufferUsage.Staging));
        using var commands = device.Factory.CreateCommandList();
        using var fence = device.Factory.CreateFence();
        device.UpdateBuffer(source, 0, value);

        commands.Begin();
        commands.CopyBuffer(source, 0, destination, 0, sizeof(uint));
        commands.End();
        device.Submit(commands, fence);
        device.WaitForIdle();

        Span<byte> bytes = stackalloc byte[sizeof(uint)];
        Assert.True(device.TryReadBuffer(destination, fence, 0, bytes));
        Assert.Equal(value, MemoryMarshal.Read<uint>(bytes));
    }
}
