using System;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;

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

readonly record struct SmokeClose(bool Closed, SmokeFailure? Error, SmokeFailure? CleanupError = null)
{
    internal int ExitCode => Error is null && CleanupError is null && Closed ? 0 : 1;

    internal static SmokeClose Read(bool validationClosed, VulkanGpuDevice? managed, Exception? cleanupError = null)
    {
        SmokeFailure? cleanup = cleanupError is null ? null : SmokeFailure.FromException("close", cleanupError);
        if (managed?.ObservedDeviceLoss is { } loss)
            return new(false, new("close", loss.Call, loss.ResultCode, "VulkanDeviceLost"), cleanup);

        return new(validationClosed && cleanup is null, cleanup);
    }
}
