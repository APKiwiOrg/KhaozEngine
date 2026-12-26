#include "pipeline_cache.hpp"

#include <utility>

namespace khaoz::vulkan {

VkResult pipeline_cache::create(std::span<const uint8_t> bytes) {
    auto request = info<VkPipelineCacheCreateInfo>(VK_STRUCTURE_TYPE_PIPELINE_CACHE_CREATE_INFO);
    request.initialDataSize = bytes.size();
    request.pInitialData = bytes.empty() ? nullptr : bytes.data();
    VkPipelineCache created{};
    const auto result = api_.vkCreatePipelineCache(device_, &request, nullptr, &created);
    if (result == VK_ERROR_DEVICE_LOST)
        check(result, {"vkCreatePipelineCache", "The GPU device was lost creating the pipeline cache"},
              KHAOZ_GPU_REASON_DEVICE_LOST);
    if (result == VK_SUCCESS)
        cache_ = created;
    return result;
}

VkPipelineCache pipeline_cache::get_or_create() {
    const std::lock_guard lock(mutex_);
    if (!attempted_) {
        static_cast<void>(create({}));
        attempted_ = true;
    }
    return cache_;
}

void pipeline_cache::seed(std::span<const uint8_t> bytes) {
    const std::lock_guard lock(mutex_);
    if (attempted_)
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_DEVICE_STATE,
                    "The pipeline cache already serves this device");
    check(create(bytes), {"vkCreatePipelineCache", "The driver refused the pipeline cache data"},
          KHAOZ_GPU_REASON_PIPELINE_CACHE_SEED);
    attempted_ = true;
}

pipeline_cache::data_size pipeline_cache::read(std::span<uint8_t> bytes) {
    const auto cache = [&] {
        const std::lock_guard lock(mutex_);
        return cache_;
    }();
    if (cache == VK_NULL_HANDLE)
        return {};
    constexpr driver_call call{"vkGetPipelineCacheData", "Could not read the pipeline cache"};
    size_t size{};
    check(api_.vkGetPipelineCacheData(device_, cache, &size, nullptr), call);
    if (size > bytes.size())
        return {.required = size};
    // A pipeline compiled between the two calls can grow the cache past the caller's bytes.
    size_t written = bytes.size();
    const auto result = api_.vkGetPipelineCacheData(device_, cache, &written, bytes.data());
    if (result == VK_INCOMPLETE) {
        check(api_.vkGetPipelineCacheData(device_, cache, &size, nullptr), call);
        return {.required = size};
    }
    check(result, call);
    return {.required = written, .written = written};
}

void pipeline_cache::clear() noexcept {
    const std::lock_guard lock(mutex_);
    if (cache_ != VK_NULL_HANDLE)
        api_.vkDestroyPipelineCache(device_, std::exchange(cache_, VK_NULL_HANDLE), nullptr);
}

} // namespace khaoz::vulkan
