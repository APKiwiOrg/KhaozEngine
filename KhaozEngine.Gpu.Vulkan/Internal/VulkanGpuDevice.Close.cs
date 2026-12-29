using System;
using Silk.NET.Vulkan;

namespace KhaozEngine.Gpu.Vulkan.Internal;

internal sealed unsafe partial class VulkanGpuDevice : IGpuDeviceCloseState
{
    static readonly GpuDeviceCloseState RetainedHeadlessDevice = new(GpuCloseRefusal.Unrecoverable, true, null);

    Exception? _terminalCloseFailure;
    GpuDeviceCloseState? _failedClose;

    GpuDeviceCloseState? IGpuDeviceCloseState.FailedClose => _failedClose;

    /// <summary>Closes the device and releases its instance lease after its native objects.</summary>
    public void Dispose()
    {
        lock (_lifecycle)
        {
            _failedClose = null;
            if (_terminalCloseFailure is { } failure)
            {
                if (_present is null) _failedClose = RetainedHeadlessDevice;
                throw failure;
            }
            if (_disposed) return;
            _disposed = true;

            if (_present is not null && _instance is not null)
            {
                CloseWindowedDevice(_present, _instance);
                return;
            }

            bool destroyDevice = _instance is not null && !_liveness.IsDead;
            try
            {
                ReleaseDeviceChildren(destroyDevice && WaitForHeadlessTeardown());
                if (destroyDevice) DestroyNativeDevice();
            }
            catch (Exception error) when (destroyDevice)
            {
                _failedClose = RetainedHeadlessDevice;
                _terminalCloseFailure = error;
                throw;
            }
            catch
            {
                _instance?.Dispose();
                throw;
            }
            _instance?.Dispose();
        }
    }

    void CloseWindowedDevice(VulkanPresentBoundary present, VulkanInstanceLease<VulkanInstance> instance)
    {
        var close = new VulkanCloseSequence();
        try
        {
            present.CloseDeviceObjects(WaitForPresentationTeardown, close);
            ReleaseWindowedChildren(close);
        }
        catch (Exception error)
        {
            close.Record("close_presentation", error);
        }

        if (close.Failure is { } failure)
        {
            _liveness.MarkDead();
            throw _terminalCloseFailure = InconclusiveClose(failure.Error, failure.Call, (ulong)_device.Handle);
        }

        ReleaseWindowOwnership(present, instance);
    }

    void ReleaseWindowOwnership(VulkanPresentBoundary present, VulkanInstanceLease<VulkanInstance> instance)
    {
        ulong? liveDevice = (ulong)_device.Handle;
        try
        {
            DestroyNativeDevice();
            liveDevice = null;
            present.ReleaseSurface();
        }
        catch (Exception error)
        {
            string call = liveDevice.HasValue ? "vkDestroyDevice" : "vkDestroySurfaceKHR";
            throw _terminalCloseFailure = InconclusiveClose(error, call, liveDevice);
        }

        instance.Dispose();
    }

    VulkanResultException InconclusiveClose(Exception error, string stage, ulong? liveDevice)
    {
        var result = error as VulkanResultException;
        string call = result?.Call ?? stage;
        return new(VulkanResultRefusal.PresentationCloseInconclusive,
            $"Vulkan retained the borrowed window because close did not complete at {call}.", error)
        {
            Call = call,
            ResultCode = result?.ResultCode,
            ResultToken = result?.ResultToken,
            DeviceHandle = liveDevice,
            WindowKind = _windowKind,
            CloseRefusal = GpuCloseRefusal.Unrecoverable,
        };
    }

    void WaitForPresentationTeardown()
    {
        if (_loss.IsLost) return;

        const string call = "vkDeviceWaitIdle (window close)";
        Result result = Instance.Api.DeviceWaitIdle(_device);
        if (!_loss.Check(result, call)) VulkanResultCodes.Require(result, call);
    }

    bool WaitForHeadlessTeardown()
    {
        Result waited = Instance.Api.DeviceWaitIdle(_device);
        if (_loss.Check(waited, "vkDeviceWaitIdle (teardown)")) return false;

        if (waited != Result.Success)
            log.Warn($"vkDeviceWaitIdle returned {VulkanResultCodes.Token(waited)} during native Vulkan device teardown.");
        return true;
    }

    void DestroyNativeDevice()
    {
        _liveness.MarkDead();
        _ownership.MarkDead();
        Instance.Api.DestroyDevice(_device, null);
    }

    void ReleaseWindowedChildren(VulkanCloseSequence close)
    {
        VulkanCloseSequence.BestEffort(() => ReportForgottenMaps(_maps.Forget()));
        close.Release("retire_setup", () => _setup.Retire(_retired, close));
        close.Release("vkDestroySampler", _pointSampler.DestroyShared);
        close.Release("vkDestroySampler", _linearSampler.DestroyShared);
        DrainForClose(close);
        close.Release("vkFreeMemory", () => _memory.Dispose(close));
        DrainForClose(close);

        int pipelineLayouts = 0, setLayouts = 0, pools = 0, modules = 0;
        close.Release("vkDestroyPipelineLayout", () => pipelineLayouts = _descriptors.PipelineLayouts.DestroyAll(close));
        close.Release("vkDestroyDescriptorSetLayout", () => setLayouts = _descriptors.SetLayouts.DestroyAll(close));
        close.Release("vkDestroyDescriptorPool", () => pools = _descriptors.Pools.DestroyAll(close));
        close.Release("vkDestroyShaderModule", () => modules = _modules.DestroyAll(close));
        close.Release("vkDestroyPipelineCache", _pipelines.DestroyAll);
        close.Release("vkDestroySemaphore (timeline)", () => _timeline.Dispose(releaseOwnedSemaphore: true));

        VulkanCloseSequence.BestEffort(() => ReportDescriptorTeardown((pipelineLayouts, setLayouts, pools)));
        VulkanCloseSequence.BestEffort(() => ReportShaderTeardown(modules));
        VulkanCloseSequence.BestEffort(ReportPipelineTeardownDiagnostics);
    }

    void DrainForClose(VulkanCloseSequence close)
    {
        close.Release("drain_retired_resources", () => _retired.DrainAll());
        if (_retired.FailedRelease is { } error) close.Record("drain_retired_resources", error);
    }

    void ReleaseDeviceChildren(bool releaseChildren)
    {
        try
        {
            ReportForgottenMaps(_maps.Forget());
            _setup.Retire(_retired);
            if (releaseChildren)
            {
                _pointSampler.DestroyShared();
                _linearSampler.DestroyShared();
                _retired.DrainAll();
                _memory.Dispose();
                _retired.DrainAll();
            }
            else
            {
                ReportAbandoned(_retired.Abandon(), _memory.Abandon());
            }

            ReportDescriptorTeardown(_descriptors.DestroyAll());
            ReportShaderTeardown(_modules.DestroyAll());
            ReportPipelineTeardown();
        }
        finally
        {
            _timeline.Dispose(releaseOwnedSemaphore: releaseChildren || !_liveness.IsDead);
        }
    }
}
