using System;
using System.Linq;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal;
using Silk.NET.Vulkan;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

/// <summary>What an adapter reports to an instance of the test's own, as the capabilities it has to give.</summary>
internal sealed unsafe record PinnedVulkanAdapter(GpuCapabilities Capabilities, uint DriverVersion, bool ReportsExecutables)
{
    // The library creates every texture for copies too.
    const ImageUsageFlags Sampled = ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit;
    const ImageUsageFlags SampledColor = Sampled | ImageUsageFlags.ColorAttachmentBit;
    const ImageUsageFlags SampledDepth = Sampled | ImageUsageFlags.DepthStencilAttachmentBit;

    // Every color format of the engine. The largest render target has to be possible in each one an adapter can draw to.
    static readonly Format[] Colors =
    [
        Format.R8G8B8A8Unorm, Format.R32Sfloat, Format.R8Unorm, Format.B8G8R8A8Unorm, Format.R16G16B16A16Sfloat,
        Format.R16G16Sfloat, Format.R32G32B32A32Sfloat,
    ];

    internal static PinnedVulkanAdapter Read(string adapterKey)
    {
        using var audit = VulkanTestAudit.Enter(VulkanTestPurpose.SupportProbe);
        using var vk = VulkanInstanceBinding.Open();
        var application = new ApplicationInfo { SType = StructureType.ApplicationInfo, ApiVersion = Vk.Version13 };
        var create = new InstanceCreateInfo { SType = StructureType.InstanceCreateInfo, PApplicationInfo = &application };
        Instance instance;
        fixed (byte* portability = "VK_KHR_portability_enumeration"u8)
        {
            byte* extension = portability;
            // The loader hides a portability driver such as MoltenVK from an instance that does not ask for it.
            if (vk.IsInstanceExtensionPresent("VK_KHR_portability_enumeration"))
            {
                create.Flags = InstanceCreateFlags.EnumeratePortabilityBitKhr;
                create.EnabledExtensionCount = 1;
                create.PpEnabledExtensionNames = &extension;
            }
            Assert.Equal(Result.Success, vk.CreateInstance(&create, null, out instance));
        }
        try
        {
            vk.CurrentInstance = instance;
            return Read(vk, Assert.Single(vk.GetPhysicalDevices(instance), device => AdapterKey(vk, device) == adapterKey));
        }
        finally
        {
            vk.DestroyInstance(instance, null);
        }
    }

    static PinnedVulkanAdapter Read(Vk vk, PhysicalDevice device)
    {
        var controls = new PhysicalDeviceFloatControlsProperties { SType = StructureType.PhysicalDeviceFloatControlsProperties };
        var properties = new PhysicalDeviceProperties2 { SType = StructureType.PhysicalDeviceProperties2, PNext = &controls };
        vk.GetPhysicalDeviceProperties2(device, &properties);
        vk.GetPhysicalDeviceFeatures(device, out var features);
        var limits = properties.Properties.Limits;

        uint extensionCount = 0;
        Assert.Equal(Result.Success, vk.EnumerateDeviceExtensionProperties(device, (byte*)null, &extensionCount, null));
        var extensions = new ExtensionProperties[extensionCount];
        fixed (ExtensionProperties* entries = extensions)
            Assert.Equal(Result.Success, vk.EnumerateDeviceExtensionProperties(device, (byte*)null, &extensionCount, entries));

        uint familyCount = 0;
        vk.GetPhysicalDeviceQueueFamilyProperties(device, &familyCount, null);
        var families = new QueueFamilyProperties[familyCount];
        fixed (QueueFamilyProperties* rows = families) vk.GetPhysicalDeviceQueueFamilyProperties(device, &familyCount, rows);
        // The device draws and dispatches on one queue, the first family that offers both.
        const QueueFlags both = QueueFlags.GraphicsBit | QueueFlags.ComputeBit;
        var queue = families.First(family => family.QueueCount > 0 && (family.QueueFlags & both) == both);

        var color = Samples(Format.R8G8B8A8Unorm, SampledColor) & limits.FramebufferColorSampleCounts;
        var shadow = Samples(Format.R32Sfloat, SampledColor) & limits.FramebufferColorSampleCounts;
        var depth = Samples(Format.D32SfloatS8Uint, SampledDepth) & limits.FramebufferDepthSampleCounts
            & limits.FramebufferStencilSampleCounts;
        uint largestTarget = Colors.Select(format => Image(format, SampledColor))
            .Where(image => (image.SampleCounts & limits.FramebufferColorSampleCounts & SampleCountFlags.Count1Bit) != 0)
            .Select(image => Math.Min(image.MaxExtent.Width, image.MaxExtent.Height))
            .Append(Math.Min(limits.MaxFramebufferWidth, limits.MaxFramebufferHeight)).Min();

        // Clip space points Y down in Vulkan, and the backend's negative viewport height already turns it over.
        var capabilities = GpuCapabilities.FromSupportedMsaaSampleCounts(clipSpaceYInverted: false, depthRangeZeroToOne: true,
            (GpuSampleCounts)(uint)(color & shadow & depth),
            Marshal.PtrToStringUTF8((nint)properties.Properties.DeviceName)!,
            samplerAnisotropy: features.SamplerAnisotropy,
            samplerLodBias: !Extends("VK_KHR_portability_subset") || SupportsLodBias(vk, device),
            supportsShadowMaps: (shadow & depth & SampleCountFlags.Count1Bit) != 0,
            supportsCompute: true, supportsCompletionFences: true) with
        {
            MaxColorAttachments = (int)Math.Min(64, Math.Min(limits.MaxColorAttachments, limits.MaxFragmentOutputAttachments)),
            MaxFragmentStorageBuffers = (int)Math.Min(limits.MaxPerStageDescriptorStorageBuffers, int.MaxValue),
            MaxStorageBufferRangeBytes = limits.MaxStorageBufferRange,
            MaxRenderTexture2DDimension = largestTarget,
            SupportsTimestamps = queue.TimestampValidBits > 0 && limits.TimestampPeriod > 0,
            SupportsShaderFloatControls = controls.ShaderSignedZeroInfNanPreserveFloat32,
        };
        return new(capabilities, properties.Properties.DriverVersion,
            Extends("VK_KHR_pipeline_executable_properties") && SupportsExecutables(vk, device));

        bool Extends(string name) => Array.Exists(extensions, entry => Marshal.PtrToStringUTF8((nint)entry.ExtensionName) == name);

        SampleCountFlags Samples(Format format, ImageUsageFlags usage) => Image(format, usage).SampleCounts;

        ImageFormatProperties Image(Format format, ImageUsageFlags usage)
            => vk.GetPhysicalDeviceImageFormatProperties(device, format, ImageType.Type2D, ImageTiling.Optimal, usage,
                ImageCreateFlags.None, out var image) == Result.Success ? image : default;
    }

    static bool SupportsExecutables(Vk vk, PhysicalDevice device)
    {
        var executables = new PhysicalDevicePipelineExecutablePropertiesFeaturesKHR
        {
            SType = StructureType.PhysicalDevicePipelineExecutablePropertiesFeaturesKhr,
        };
        var features = new PhysicalDeviceFeatures2 { SType = StructureType.PhysicalDeviceFeatures2, PNext = &executables };
        vk.GetPhysicalDeviceFeatures2(device, &features);
        return executables.PipelineExecutableInfo;
    }

    /// <summary>Vulkan has the bias everywhere except where a portability driver takes it away.</summary>
    static bool SupportsLodBias(Vk vk, PhysicalDevice device)
    {
        var portability = new PhysicalDevicePortabilitySubsetFeaturesKHR
        {
            SType = StructureType.PhysicalDevicePortabilitySubsetFeaturesKhr,
        };
        var features = new PhysicalDeviceFeatures2 { SType = StructureType.PhysicalDeviceFeatures2, PNext = &portability };
        vk.GetPhysicalDeviceFeatures2(device, &features);
        return portability.SamplerMipLodBias;
    }

    static string AdapterKey(Vk vk, PhysicalDevice device)
    {
        var id = new PhysicalDeviceIDProperties { SType = StructureType.PhysicalDeviceIDProperties };
        var properties = new PhysicalDeviceProperties2 { SType = StructureType.PhysicalDeviceProperties2, PNext = &id };
        vk.GetPhysicalDeviceProperties2(device, &properties);
        return "uuid:" + Convert.ToHexStringLower(new ReadOnlySpan<byte>(id.DeviceUuid, 16));
    }
}
