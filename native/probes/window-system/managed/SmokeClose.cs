using KhaozEngine.Gpu.Vulkan.Internal;

namespace KhaozEngine.Probes.VulkanWindow;

sealed record SmokeFailure(string Operation, string? Call, int? Result, string Type);

readonly record struct SmokeClose(bool Closed, SmokeFailure? Error)
{
    internal static SmokeClose Read(bool validationClosed, VulkanGpuDevice? managed)
        => managed?.ObservedDeviceLoss is { } loss
            ? new(false, new("close", loss.Call, loss.ResultCode, "VulkanDeviceLost"))
            : new(validationClosed, null);
}
