#include "dispatch.hpp"

#include <algorithm>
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
    result.features = gpu::abi_u32(KHAOZ_GPU_FEATURE_COMPLETION_FENCES) | gpu::abi_u32(KHAOZ_GPU_FEATURE_COMPUTE) |
                      gpu::abi_u32(KHAOZ_GPU_FEATURE_EXPLICIT_RESOLVE);
    constexpr auto shadow_color = gpu::abi_u32(KHAOZ_GPU_FORMAT_R32_FLOAT);
    constexpr auto shadow_depth = gpu::abi_u32(KHAOZ_GPU_FORMAT_D32_FLOAT_S8_UINT);
    if ((attachment_samples_[shadow_color].sampled_color & attachment_samples_[shadow_depth].depth &
         VK_SAMPLE_COUNT_1_BIT) != 0)
        result.features |= gpu::abi_u32(KHAOZ_GPU_FEATURE_SHADOW_MAPS);
    result.sample_count_mask = sample_count_mask_;
    std::ranges::copy(attachment_samples_, result.attachment_samples);
    result.diagnostics_available = physical.pipeline_statistics ? 1u : 0u;
    if (timestamps_supported()) {
        result.features |= gpu::abi_u32(KHAOZ_GPU_FEATURE_TIMESTAMPS);
        result.timestamp_valid_bits = physical.timestamp_valid_bits;
        result.timestamp_period_bits =
            std::bit_cast<uint64_t>(static_cast<double>(physical.properties.limits.timestampPeriod));
    }
    return result;
}

void device::require_resolve_recording(gpu::resolve_recording recording) {
    std::lock_guard lock(mutex);
    require_operational();
    require_recording(recording.owner, recording.commands);
}

} // namespace khaoz::vulkan
