using System;
using System.Collections.Generic;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_window_device_feature;

namespace KhaozEngine.Gpu.Qualification;

public sealed record StartupDeviceIdentity(GpuBackendKind NativeBackend, string Name, bool? Software, GpuSampleCounts SampleCounts,
    bool Compute, bool CompletionFences, bool Timestamps, int MaxColorAttachments, uint MaxRenderTexture2DDimension,
    int MaxFragmentStorageBuffers, uint MaxStorageBufferRangeBytes, StartupFormatMasks NativeFormatMasks,
    IReadOnlyDictionary<GpuPixelFormat, IReadOnlyList<GpuTextureUsage>>? AttachmentUsages, StartupVulkanIdentity? Vulkan)
{
    internal static unsafe StartupDeviceIdentity Read(IGpuDevice device)
    {
        var native = new khaoz_gpu_device_info_v4
        {
            size = (uint)sizeof(khaoz_gpu_device_info_v4),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            backend = uint.MaxValue,
        };
        int status = khaoz_gpu_device_describe_v4(((INativeGpuToken)device).NativeToken, &native, null);
        if (status != (int)khaoz_status_code.KHAOZ_OK)
            throw new InvalidOperationException("The native device could not report its backend and capabilities.");
        var backend = (khaoz_gpu_backend)native.backend switch
        {
            khaoz_gpu_backend.KHAOZ_GPU_BACKEND_VULKAN => GpuBackendKind.VulkanNative,
            khaoz_gpu_backend.KHAOZ_GPU_BACKEND_METAL => GpuBackendKind.MetalNative,
            _ => throw new InvalidOperationException("The native device reported an unknown backend."),
        };
        if (backend != device.Backend)
            throw new InvalidOperationException("The managed and native graphics APIs disagreed.");

        var caps = device.Capabilities;
        var gpuFormats = native.capabilities.legacy;
        return new(backend, caps.DeviceName, device.Diagnostics.SoftwareAdapter, caps.SupportedMsaaSampleCounts,
            caps.SupportsCompute, caps.SupportsCompletionFences, caps.SupportsTimestamps, caps.MaxColorAttachments,
            caps.MaxRenderTexture2DDimension, caps.MaxFragmentStorageBuffers, caps.MaxStorageBufferRangeBytes,
            new(gpuFormats.color_attachment_formats, gpuFormats.sampled_color_attachment_formats,
                gpuFormats.depth_attachment_formats, gpuFormats.sampled_depth_attachment_formats,
                native.capabilities.storage_texture_formats),
            caps.AttachmentUsages, device is CppGpuDevice vulkan ? StartupVulkanIdentity.Read(vulkan) : null);
    }
}

public sealed record StartupFormatMasks(uint ColorAttachments, uint SampledColorAttachments, uint DepthAttachments,
    uint SampledDepthAttachments, uint StorageTextures);

public sealed record StartupVulkanIdentity(string AdapterKey, string Driver, StartupVulkanPresentation? Presentation)
{
    internal static StartupVulkanIdentity Read(CppGpuDevice device)
    {
        var config = device.DiagnosticConfiguration;
        return new(config.AdapterKey, config.Driver,
            device is CppGpuWindowDevice window ? StartupVulkanPresentation.Read(window) : null);
    }
}

/// <summary>How the device learns that a presented image is free again.</summary>
public enum StartupPresentCompletion { KhrFence, ExtFence, QueueIdle }

public sealed record StartupVulkanPresentation(uint GraphicsQueue, uint PresentQueue, uint DriverId, string? DriverUuid,
    uint ApiVersion, uint InstanceApiVersion, uint InstanceFeatures, uint DeviceFeatures, uint PresentMode,
    StartupPresentCompletion? Completion)
{
    // The header names this bit from ABI 40 on. An older library refuses a driver without present fences.
    const khaoz_gpu_window_device_feature PresentQueueIdle = (khaoz_gpu_window_device_feature)64;

    internal static StartupVulkanPresentation Read(CppGpuWindowDevice device)
    {
        var facts = device.ReadPresentationObservation();
        ReadOnlySpan<byte> uuid = facts.driver_uuid;
        return new(facts.graphics_queue_family, facts.present_queue_family, facts.driver_id,
            uuid.ContainsAnyExcept((byte)0) ? Convert.ToHexStringLower(uuid) : null, facts.api_version,
            facts.instance_api_version, facts.instance_features, facts.device_features, facts.present_mode,
            ReadCompletion((khaoz_gpu_window_device_feature)facts.device_features));
    }

    static StartupPresentCompletion? ReadCompletion(khaoz_gpu_window_device_feature features)
        => (features & (KHAOZ_GPU_WINDOW_DEVICE_KHR_PRESENT_FENCE | KHAOZ_GPU_WINDOW_DEVICE_EXT_PRESENT_FENCE | PresentQueueIdle)) switch
        {
            KHAOZ_GPU_WINDOW_DEVICE_KHR_PRESENT_FENCE => StartupPresentCompletion.KhrFence,
            KHAOZ_GPU_WINDOW_DEVICE_EXT_PRESENT_FENCE => StartupPresentCompletion.ExtFence,
            PresentQueueIdle => StartupPresentCompletion.QueueIdle,
            _ => null,
        };
}
