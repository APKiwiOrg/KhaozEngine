using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class StagingBufferReadbackGpuTests
{
    [GpuFact(RequiresCompletionFences = true)]
    public void CompletedReadRefusesAnOpenWriteMapThenReturnsThePayload()
    {
        using var context = GpuDeviceContext.CreateHeadless();
        var device = context.GpuDevice;
        using var source = device.Factory.CreateBuffer(new(16, GpuBufferUsage.VertexBuffer));
        using var staging = device.Factory.CreateBuffer(new(16, GpuBufferUsage.Staging));
        using var commands = device.Factory.CreateCommandList();
        using var fence = device.Factory.CreateFence();
        const uint payload = 0xace3115c;

        using (GpuRecording.Open(device, commands, nameof(StagingBufferReadbackGpuTests)))
        {
            commands.UpdateBuffer(source, 0, payload);
            commands.CopyBuffer(source, 0, staging, 0, sizeof(uint));
        }
        device.Submit(commands, fence);
        device.WaitForIdle();

        byte[] bytes = [0xa5, 0xa5, 0xa5, 0xa5];
        _ = device.Map(staging, GpuMapMode.Write);
        try
        {
            var error = Assert.Throws<GpuStagingMapStateException>(
                () => device.TryReadBuffer(staging, fence, 0, bytes));
            Assert.Equal(GpuStagingMapRefusal.AlreadyMapped, error.Reason);
            Assert.Equal(device.Backend, error.Backend);
            Assert.Equal(GpuMapMode.Write, error.ExistingMode);
            Assert.Equal(GpuMapMode.Read, error.RequestedMode);
            Assert.Equal(0xa5a5a5a5u, MemoryMarshal.Read<uint>(bytes));
        }
        finally
        {
            device.Unmap(staging);
        }

        Assert.True(device.TryReadBuffer(staging, fence, 0, bytes));
        Assert.Equal(payload, MemoryMarshal.Read<uint>(bytes));
    }
}
