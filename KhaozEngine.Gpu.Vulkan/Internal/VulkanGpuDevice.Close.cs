using Silk.NET.Vulkan;

namespace KhaozEngine.Gpu.Vulkan.Internal;

internal sealed unsafe partial class VulkanGpuDevice
{
    /// <summary>Closes the device and releases its instance lease after its native objects.</summary>
    public void Dispose()
    {
        lock (_lifecycle)
        {
            if (_disposed) return;
            _disposed = true;

            if (_present is not null && _instance is not null)
            {
                ClosePresentation(_present);
                ReleaseDeviceChildren(releaseChildren: true);
                DestroyNativeDevice();
                _present.ReleaseSurface();
                _instance.Dispose();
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

    void ClosePresentation(VulkanPresentBoundary present)
    {
        try
        {
            present.CloseDeviceObjects(WaitForPresentationTeardown);
        }
        catch (VulkanResultException error)
        {
            _disposed = false;
            throw new VulkanResultException(VulkanResultRefusal.PresentationCloseInconclusive,
                $"Vulkan retained the windowed device because close did not complete at {error.Call}.")
            {
                Call = error.Call,
                ResultCode = error.ResultCode,
                ResultToken = error.ResultToken,
                DeviceHandle = (ulong)_device.Handle,
                WindowKind = _windowKind,
            };
        }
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
        _timeline.Dispose(releaseOwnedSemaphore: releaseChildren || !_liveness.IsDead);
    }
}
