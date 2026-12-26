using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;

namespace KhaozEngine.Probes.VulkanWindow;

sealed record SmokeFailure(string Operation, string? Call, int? Result, string Type, string? Reason = null)
{
    internal static SmokeFailure FromException(string operation, Exception error)
    {
        var driver = error as VulkanResultException;
        string? call = driver?.Call ?? (error as VulkanValidationException)?.Site
            ?? (error as VulkanPresentationException)?.Command;
        return new(operation, call, driver?.ResultCode, error.GetType().Name, driver?.Reason.ToString());
    }
}

readonly record struct SmokeClose(bool Closed, SmokeFailure? Error, SmokeFailure? CleanupError = null,
    SmokeFailure? DeviceLoss = null)
{
    internal int ExitCode => Error is null && CleanupError is null && Closed ? 0 : 1;

    internal static SmokeClose Read(bool validationClosed, IGpuDevice? device, Exception? cleanupError = null,
        SmokeFailure? bodyError = null)
    {
        SmokeFailure? cleanup = cleanupError is null ? null : SmokeFailure.FromException("close", cleanupError);
        var observed = device is CppGpuDevice cpp ? cpp.ObservedDeviceLoss : (device as VulkanGpuDevice)?.ObservedDeviceLoss;
        if (observed is { } loss)
        {
            var deviceLoss = new SmokeFailure("close", loss.Call, loss.ResultCode, "VulkanDeviceLost");
            return new(false, bodyError ?? deviceLoss, cleanup, bodyError is null ? null : deviceLoss);
        }

        return bodyError is null ? new(validationClosed && cleanup is null, cleanup) : new(false, bodyError, cleanup);
    }
}
