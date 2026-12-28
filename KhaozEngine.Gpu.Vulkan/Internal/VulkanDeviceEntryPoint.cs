using Silk.NET.Vulkan;

namespace KhaozEngine.Gpu.Vulkan.Internal;

/// <summary>Creates a device without binding the instance's shared entry points to it.</summary>
internal static unsafe class VulkanDeviceEntryPoint
{
    internal const string CreateName = "vkCreateDevice";

    // Silk's CreateDevice switches the entry point table shared by every device on the instance.
    internal static Result Create(Vk vk, Instance instance, PhysicalDevice physicalDevice,
        in DeviceCreateInfo info, out Device device)
    {
        var create = (delegate* unmanaged<PhysicalDevice, DeviceCreateInfo*, AllocationCallbacks*, Device*, Result>)
            (nint)vk.GetInstanceProcAddr(instance, CreateName);
        if (create == null)
            throw VulkanBackendCreationChecks.ThisMachineCannot(VulkanGlobalEntryPoints.MissingEntryPoint(CreateName));

        device = default;
        fixed (DeviceCreateInfo* request = &info)
        fixed (Device* handle = &device)
            return create(physicalDevice, request, null, handle);
    }
}
