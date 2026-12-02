using System;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_gpu_device_feature;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal static unsafe class CppGpuCapabilityRead
{
    internal static GpuCapabilities Read(in khaoz_gpu_device_info_v3 current)
    {
        var info = current.legacy;
        string name = VulkanCapabilityRead.ReportedDeviceName(Marshal.PtrToStringUTF8((nint)(&info.adapter_name.e0)));
        return GpuCapabilities.FromSupportedMsaaSampleCounts(
            clipSpaceYInverted: VulkanCapabilityRead.ClipSpaceYInverted,
            depthRangeZeroToOne: VulkanCapabilityRead.DepthRangeZeroToOne,
            supportedMsaaSampleCounts: (GpuSampleCounts)current.sample_count_mask,
            deviceName: name,
            samplerAnisotropy: info.sampler_anisotropy != 0,
            samplerLodBias: info.sampler_lod_bias != 0,
            supportsShadowMaps: Has(in current, KHAOZ_GPU_FEATURE_SHADOW_MAPS),
            supportsCompute: Has(in current, KHAOZ_GPU_FEATURE_COMPUTE),
            supportsCompletionFences: Has(in current, KHAOZ_GPU_FEATURE_COMPLETION_FENCES)) with
        {
            MaxFragmentStorageBuffers = (int)Math.Min(current.max_fragment_storage_buffers, int.MaxValue),
            MaxStorageBufferRangeBytes = current.max_storage_buffer_range_bytes,
            SupportsShaderFloatControls = info.shader_float_controls != 0,
            SupportsTimestamps = Has(in current, KHAOZ_GPU_FEATURE_TIMESTAMPS),
            AttachmentUsages = CppAttachmentCapabilities.Read(in info),
            MaxColorAttachments = (int)info.max_color_attachments,
            MaxRenderTexture2DDimension = info.max_render_texture_dimension,
        };
    }

    internal static bool Has(in khaoz_gpu_device_info_v3 current, khaoz_gpu_device_feature feature)
        => (current.features & (uint)feature) != 0;
}
