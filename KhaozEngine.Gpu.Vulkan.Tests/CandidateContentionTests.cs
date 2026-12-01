using System;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeTheory]
    [Trait("VulkanFixture", "Required")]
    [InlineData("foreign")]
    [InlineData("stale")]
    [InlineData("unaligned")]
    public async Task ReadbackRefusesInvalidArgumentsDuringSubmission(string invalid)
    {
        using var fixture = new CandidateFixture();
        using var foreign = Assert.IsType<CppGpuDevice>(Open());
        using var otherFence = Assert.IsType<CppGpuFence>(foreign.Factory.CreateFence());
        using var device = Assert.IsType<CppGpuDevice>(Open());
        var expired = Assert.IsType<CppGpuFence>(device.Factory.CreateFence());
        ulong token = expired.Handle;
        expired.Dispose();
        var stale = new CppGpuFence(device, token);
        using var completion = device.Factory.CreateFence();
        using var staging = Staging(device);
        using var commands = device.Factory.CreateCommandList();
        RecordTransfer(device, staging, commands);

        fixture.Invoke(CandidateFixture.Command.HoldSubmit);
        Task submission = Task.Run(() => device.Submit(commands, completion));
        fixture.Invoke(CandidateFixture.Command.AwaitSubmit);
        byte[] destination = [0x68, 0x68, 0x68, 0x68];
        Exception? refusal;
        try
        {
            IGpuFence fence = invalid switch { "foreign" => otherFence, "stale" => stale, _ => completion };
            uint offset = invalid == "unaligned" ? 1u : 0u;
            refusal = Record.Exception(() => { device.TryReadBuffer(staging, fence, offset, destination); });
        }
        finally
        {
            fixture.Invoke(CandidateFixture.Command.ReleaseSubmit);
            await submission;
        }

        switch (invalid)
        {
            case "foreign":
                var ownership = Assert.IsType<GpuResourceOwnershipArgumentException>(refusal);
                Assert.Equal(GpuResourceOwnershipRefusal.DifferentDevice, ownership.Reason);
                Assert.Equal("completion", ownership.ParamName);
                Assert.Equal(otherFence.Handle, ownership.ResourceHandle);
                Assert.Equal(device.Handle, ownership.ExpectedOwner);
                Assert.Equal(foreign.Handle, ownership.ActualOwner);
                break;
            case "stale":
                var disposed = Assert.IsType<GpuResourceOwnershipDisposedException>(refusal);
                Assert.Equal(GpuResourceOwnershipRefusal.NativeHandleReleased, disposed.Reason);
                Assert.Equal("fence", disposed.NativeHandleKind);
                break;
            case "unaligned":
                var alignment = Assert.IsType<ArgumentOutOfRangeException>(refusal);
                Assert.Equal("offsetBytes", alignment.ParamName);
                break;
        }

        Assert.All(destination, value => Assert.Equal((byte)0x68, value));
        device.WaitForIdle();
        Assert.Equal(Data, Read(device, staging, completion));
        AssertValidated(device);
        AssertValidated(foreign);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public async Task ChildDisposalSurvivesFailedDeviceTeardown()
    {
        using var fixture = new CandidateFixture();
        using var device = Assert.IsType<CppGpuDevice>(Open());
        using var child = Assert.IsType<CppGpuFence>(device.Factory.CreateFence());
        var nativeProbe = new CppGpuFence(device, child.Handle);
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        commands.End();

        fixture.Invoke(CandidateFixture.Command.HoldSubmit);
        Task submission = Task.Run(() => device.Submit(commands));
        fixture.Invoke(CandidateFixture.Command.AwaitSubmit);
        Task<Exception?> teardown = Task.Run<Exception?>(() => Record.Exception(device.Dispose));
        lock (device.Lifetime)
            while (!device.IsDisposing)
                Monitor.Wait(device.Lifetime);

        try
        {
            child.Dispose();
        }
        finally
        {
            fixture.Invoke(CandidateFixture.Command.FailNextIdle);
            fixture.Invoke(CandidateFixture.Command.ReleaseSubmit);
            await submission;
        }

        var failure = Assert.IsType<VulkanResultException>(await teardown);
        Assert.Equal(VulkanResultRefusal.NativeCallFailed, failure.Reason);
        Assert.Equal("vkDeviceWaitIdle", failure.Call);
        Assert.Equal(-1, failure.ResultCode);
        Assert.Equal("VK_ERROR_OUT_OF_HOST_MEMORY", failure.ResultToken);
        Assert.Throws<GpuResourceOwnershipDisposedException>(() => _ = child.Signaled);

        Assert.False(nativeProbe.Signaled);
        device.WaitForIdle();
        var released = Assert.Throws<GpuResourceOwnershipDisposedException>(() => _ = nativeProbe.Signaled);
        Assert.Equal(GpuResourceOwnershipRefusal.NativeHandleReleased, released.Reason);
        AssertValidated(device);
    }
}
