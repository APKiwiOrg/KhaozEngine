#include "dispatch.hpp"
#include "gpu/legacy_vulkan.hpp"

#include <algorithm>
#include <cstddef>
#include <limits>

using namespace khaoz::gpu;

khaoz_status khaoz::vulkan::legacy::device_seed_pipeline_cache(khaoz_gpu_handle owner, const uint8_t* bytes,
                                                               uint64_t byte_count, khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](device& target, device_state_lock& lock) {
        if (bytes == nullptr || byte_count == 0 || byte_count > std::numeric_limits<size_t>::max())
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "Pipeline cache data is required");
        target.while_unlocked(lock, [&] { target.cached_pipelines.seed({bytes, static_cast<size_t>(byte_count)}); });
    });
}

khaoz_status khaoz::vulkan::legacy::device_read_pipeline_cache(khaoz_gpu_handle owner, uint8_t* bytes,
                                                               uint64_t byte_capacity,
                                                               khaoz_gpu_pipeline_cache_info* result,
                                                               khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](device& target, device_state_lock& lock) {
        static_cast<void>(descriptor(result));
        if ((bytes == nullptr && byte_capacity != 0) || byte_capacity > std::numeric_limits<size_t>::max())
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT,
                   "Pipeline cache bytes are required");
        target.require_live();
        const auto size = target.while_unlocked(
            lock, [&] { return target.cached_pipelines.read({bytes, static_cast<size_t>(byte_capacity)}); });
        target.require_live();
        const auto& adapter = target.physical.properties;
        khaoz_gpu_pipeline_cache_info info{};
        info.size = sizeof(info);
        info.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        info.vendor_id = adapter.vendorID;
        info.device_id = adapter.deviceID;
        info.driver_version = adapter.driverVersion;
        std::ranges::copy(adapter.pipelineCacheUUID, info.cache_uuid);
        info.required_bytes = size.required;
        info.written_bytes = size.written;
        *result = info;
    });
}
