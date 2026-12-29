using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeTheory]
    [Trait("VulkanFixture", "Required")]
    [InlineData(false)]
    [InlineData(true)]
    public void CloseDrainWaitsOnlyForSubmittedCommands(bool pending)
    {
        using var device = Assert.IsType<CppGpuDevice>(Open());
        var drain = Assert.IsAssignableFrom<IGpuCloseDrain>(device);
        device.DrainForClose(0);

        using var commands = device.Factory.CreateCommandList();
        using var fence = device.Factory.CreateFence();
        commands.Begin();
        commands.End();
        device.Submit(commands, fence);
        if (pending)
        {
            var failure = Assert.Throws<VulkanResultException>(() => device.DrainForClose(0));
            Assert.Equal(VulkanResultRefusal.PresentationCloseInconclusive, failure.Reason);
            var outcome = (IGpuCloseOutcome)failure;
            Assert.Equal(GpuCloseRefusal.WorkPending, outcome.CloseRefusal);
            Assert.True(outcome.MayHideWindow);
            Assert.Equal(device.Handle, failure.DeviceHandle);
            Assert.Equal("vkWaitSemaphores", failure.Call);
        }

        drain.DrainForClose();
        Assert.True(fence.Signaled);
        commands.Begin();
        commands.End();
        device.Submit(commands);
        device.WaitForIdle();
        AssertValidated(device);
    }

    [NativeTheory]
    [Trait("VulkanFixture", "Required")]
    [Trait("Issue", "2402")]
    [InlineData((int)khaoz_gpu_reason.KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE, "window_call", GpuCloseRefusal.DeviceBusy)]
    [InlineData((int)khaoz_gpu_reason.KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE, "submission_admission", GpuCloseRefusal.DeviceBusy)]
    [InlineData((int)khaoz_gpu_reason.KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE, "detach_device", GpuCloseRefusal.WorkPending)]
    [InlineData((int)khaoz_gpu_reason.KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY, null, GpuCloseRefusal.DeviceBusy)]
    [InlineData((int)khaoz_gpu_reason.KHAOZ_GPU_REASON_WINDOW_THREAD, null, GpuCloseRefusal.OwnerThreadRequired)]
    [InlineData((int)khaoz_gpu_reason.KHAOZ_GPU_REASON_VALIDATION_REENTRY, null, GpuCloseRefusal.DeviceBusy)]
    [InlineData((int)khaoz_gpu_reason.KHAOZ_GPU_REASON_DRIVER, "vkDeviceWaitIdle", GpuCloseRefusal.WorkPending)]
    public unsafe void DestroyRefusalsTellTheWindowHostWhatToDo(int nativeReason, string? operation,
        GpuCloseRefusal reason)
    {
        nint call = Marshal.StringToCoTaskMemUTF8(operation);
        try
        {
            var native = new khaoz_gpu_refusal
            {
                reason = (uint)nativeReason,
                actual_kind = (uint)khaoz_gpu_window_kind.KHAOZ_GPU_WINDOW_XLIB,
                driver_call = (sbyte*)call,
            };
            GpuDeviceCloseState? state = null;
            var error = Record.Exception(() => CppGpuCall.CheckDestroy((int)khaoz_status_code.KHAOZ_ERROR_FAULTED,
                in native, GpuWindowKind.X11, out state));
            Assert.NotNull(error);
            if (error is IGpuCloseOutcome { CloseRefusal: { } closeReason } outcome)
            {
                Assert.Equal(reason, closeReason);
                Assert.True(outcome.MayHideWindow);
                Assert.Equal(GpuWindowKind.X11, outcome.WindowKind);
            }
            else
            {
                Assert.NotNull(state);
                Assert.Equal(reason, state.Reason);
                Assert.True(state.MayHideWindow);
                Assert.Equal(GpuWindowKind.X11, state.WindowKind);
            }
        }
        finally { Marshal.FreeCoTaskMem(call); }
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void CloseDrainAfterADeviceLossEndsQuietly()
    {
        using var fixture = new CandidateFixture();
        using var device = Assert.IsType<CppGpuDevice>(Open());
        var drain = Assert.IsAssignableFrom<IGpuCloseDrain>(device);
        drain.DrainForClose();
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        commands.End();
        fixture.Invoke(CandidateFixture.Command.LoseNextSubmit);
        device.Submit(commands);
        Assert.True(device.Diagnostics.IsDeviceLost);

        drain.DrainForClose();
        device.DrainForClose(0);
    }
}
