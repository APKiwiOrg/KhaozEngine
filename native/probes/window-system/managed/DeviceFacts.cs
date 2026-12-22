using System;
using System.Globalization;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Windowing;

namespace KhaozEngine.Probes.VulkanWindow;

static class DeviceFacts
{
    internal static void Read(AppWindow window, SmokeReceipt receipt)
    {
        switch (window.GpuDevice)
        {
            case VulkanGpuDevice managed:
                var driver = managed.WindowDriver!;
                receipt.DeviceUuid = driver.DeviceUuid;
                receipt.DriverUuid = driver.DriverUuid;
                receipt.DriverVersion = driver.Version;
                receipt.DriverId = driver.DriverId;
                receipt.ApiVersion = driver.ApiVersion;
                receipt.GraphicsQueue = receipt.PresentQueue = managed.GraphicsQueueFamily;
                receipt.InstanceFeatures = managed.WindowInstanceFeatures;
                receipt.DeviceFeatures = managed.WindowDeviceFeatures;
                break;
            case CppGpuWindowDevice cpp:
                receipt.DeviceUuid = cpp.DiagnosticConfiguration.AdapterKey["uuid:".Length..];
                receipt.DriverVersion = uint.Parse(cpp.DiagnosticConfiguration.Driver.Split('=')[1],
                    CultureInfo.InvariantCulture);
                var observation = cpp.ReadPresentationObservation();
                receipt.GraphicsQueue = observation.graphics_queue_family;
                receipt.PresentQueue = observation.present_queue_family;
                ReadOnlySpan<byte> driverUuid = observation.driver_uuid;
                receipt.DriverUuid = Convert.ToHexStringLower(driverUuid);
                receipt.DriverId = observation.driver_id;
                receipt.ApiVersion = observation.api_version;
                receipt.InstanceFeatures = WindowFeatures.ReadInstance(observation);
                receipt.DeviceFeatures = WindowFeatures.ReadDevice(observation);
                break;
        }
    }
}
