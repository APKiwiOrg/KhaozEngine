using System.Collections.Generic;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Probes.WindowSystem;

namespace KhaozEngine.Probes.VulkanWindow;

sealed class SmokeReceipt(string provider) : WindowRecord
{
    public string Provider { get; } = provider;
    public string? Minimize { get; set; }
    public object? MinimizeObservation { get; set; }
    public uint Abi => LoadedNative?.Abi ?? 0;
    public NativeImage? LoadedNative { get; set; }
    public VulkanWindowInstanceFeatures? InstanceFeatures { get; set; }
    public VulkanWindowDeviceFeatures? DeviceFeatures { get; set; }
    public uint DriverVersion { get; set; }
    public uint DriverId { get; set; }
    public uint ApiVersion { get; set; }
    public string? DriverUuid { get; set; }
    public string? DeviceUuid { get; set; }
    public uint? GraphicsQueue { get; set; }
    public uint? PresentQueue { get; set; }
    public List<GenerationCost>? GenerationCosts { get; set; }
    public WindowRecord? Successor { get; set; }
    public List<PresentIdleStep>? PresentIdle { get; set; }
    public SmokeFailure? Error { get; set; }
    public SmokeFailure? CleanupError { get; set; }
    public SmokeFailure? DeviceLoss { get; set; }
}
