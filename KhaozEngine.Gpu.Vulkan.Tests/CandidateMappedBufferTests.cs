using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void MappedBufferReadbackRefusesWithBothModes(bool candidate)
    {
        using var device = candidate ? Open() : new VulkanBackendProvider().CreateHeadless().Device;
        using var buffer = Staging(device);
        using var commands = device.Factory.CreateCommandList();
        using var fence = device.Factory.CreateFence();
        RecordTransfer(device, buffer, commands);
        device.Submit(commands, fence);
        device.WaitForIdle();

        byte[] destination = [0, 0, 0, 0];
        _ = device.Map(buffer, GpuMapMode.Write);
        try
        {
            var error = Assert.Throws<GpuStagingMapStateException>(
                () => device.TryReadBuffer(buffer, fence, 0, destination));
            Assert.Equal(GpuStagingMapRefusal.AlreadyMapped, error.Reason);
            Assert.Equal(device.Backend, error.Backend);
            Assert.Equal(GpuMapMode.Write, error.ExistingMode);
            Assert.Equal(GpuMapMode.Read, error.RequestedMode);
            Assert.Equal(new byte[4], destination);
        }
        finally
        {
            device.Unmap(buffer);
        }
        Assert.Equal(Data, Read(device, buffer, fence));
        AssertProviderValidated(device, candidate);
    }

    [NativeFact]
    public void MappedBufferCopyAndUpdatesReportTheUsingCommand()
    {
        using var device = Open();
        using var buffer = Staging(device);
        using var target = Staging(device);
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        _ = device.Map(buffer, GpuMapMode.ReadWrite);
        try
        {
            AssertUsedWhileMapped(device, GpuMapMode.ReadWrite, nameof(IGpuCommandList.CopyBuffer),
                () => commands.CopyBuffer(buffer, 0, target, 0, sizeof(uint)));
            AssertUsedWhileMapped(device, GpuMapMode.ReadWrite, nameof(IGpuCommandList.UpdateBuffer),
                () => commands.UpdateBuffer(buffer, 0, Data));
            AssertUsedWhileMapped(device, GpuMapMode.ReadWrite, nameof(IGpuDevice.UpdateBuffer),
                () => device.UpdateBuffer(buffer, 0, Data));
        }
        finally
        {
            device.Unmap(buffer);
        }
        commands.UpdateBuffer(buffer, 0, Data);
        commands.End();
        device.Submit(commands);
        device.WaitForIdle();
        AssertValidated(device);
    }

    static void AssertUsedWhileMapped(IGpuDevice device, GpuMapMode mode, string command, Action operation)
    {
        var error = Assert.Throws<GpuStagingMapStateException>(operation);
        Assert.Equal(GpuStagingMapRefusal.UsedWhileMapped, error.Reason);
        Assert.Equal(device.Backend, error.Backend);
        Assert.Equal(mode, error.ExistingMode);
        Assert.Equal(command, error.Command);
    }
}
