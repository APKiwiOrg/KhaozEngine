#include "dispatch.hpp"

#include <bit>

namespace khaoz::vulkan {

khaoz_gpu_device_info_v3 device::describe_capabilities(khaoz_gpu_handle) {
    std::lock_guard lock(mutex);

    khaoz_gpu_device_info_v3 result{};
    result.size = static_cast<uint32_t>(sizeof(result));
    result.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    result.legacy = describe();
    result.max_fragment_storage_buffers = physical.properties.limits.maxPerStageDescriptorStorageBuffers;
    result.max_storage_buffer_range_bytes = physical.properties.limits.maxStorageBufferRange;
    result.features = gpu::abi_u32(KHAOZ_GPU_FEATURE_COMPLETION_FENCES);
    result.diagnostics_available = physical.pipeline_statistics ? 1u : 0u;
    if (timestamps_supported()) {
        result.features |= gpu::abi_u32(KHAOZ_GPU_FEATURE_TIMESTAMPS);
        result.timestamp_valid_bits = physical.timestamp_valid_bits;
        result.timestamp_period_bits =
            std::bit_cast<uint64_t>(static_cast<double>(physical.properties.limits.timestampPeriod));
    }
    result.sample_count_mask = 1;
    for (uint32_t format = 0; format < std::size(result.attachment_samples); ++format) {
        const auto samples = [bit = 1u << format](uint32_t formats) -> uint32_t { return (formats & bit) != 0; };
        result.attachment_samples[format] = {
            samples(result.legacy.color_attachment_formats), samples(result.legacy.sampled_color_attachment_formats),
            samples(result.legacy.depth_attachment_formats), samples(result.legacy.sampled_depth_attachment_formats)};
    }
    return result;
}

void device::require_resolve_recording(gpu::resolve_recording recording) {
    std::lock_guard lock(mutex);
    require_live();
    require_recording(recording.owner, recording.commands);
}

} // namespace khaoz::vulkan
