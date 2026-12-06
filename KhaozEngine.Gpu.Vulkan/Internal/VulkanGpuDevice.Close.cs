using System;
using Silk.NET.Vulkan;

namespace KhaozEngine.Gpu.Vulkan.Internal;

internal sealed unsafe partial class VulkanGpuDevice
{
    VulkanResultException? _terminalCloseFailure;

    /// <summary>Closes the device and releases its instance lease after its native objects.</summary>
    public void Dispose()
    {
        lock (_lifecycle)
        {
            if (_terminalCloseFailure is { } failure) throw failure;
            if (_disposed) return;
            _disposed = true;

            if (_present is not null && _instance is not null)
            {
                CloseWindowedDevice(_present, _instance);
                return;
            }

            try
            {
                bool destroyDevice = _instance is not null && !_liveness.IsDead;
                ReleaseDeviceChildren(destroyDevice && WaitForHeadlessTeardown());
                if (destroyDevice) DestroyNativeDevice();
            }
            finally
            {
                _instance?.Dispose();
            }
        }
    }

    void CloseWindowedDevice(VulkanPresentBoundary present, VulkanInstanceLease<VulkanInstance> instance)
    {
        ClosePresentation(present);
        try
        {
            ReleaseDeviceChildren(releaseChildren: true);
        }
        finally
        {
            ReleaseWindowOwnership(present, instance);
        }
    }

    void ClosePresentation(VulkanPresentBoundary present)
    {
        try
        {
            present.CloseDeviceObjects(WaitForPresentationTeardown);
        }
        catch (VulkanResultException error)
        {
            _disposed = false;
            throw InconclusiveClose(error, "close_presentation", (ulong)_device.Handle);
        }
        catch (Exception error)
        {
            throw _terminalCloseFailure = InconclusiveClose(error, "close_presentation", (ulong)_device.Handle);
        }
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
        };
    }

    void WaitForPresentationTeardown()
    {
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
