#pragma once

#include "vulkan.hpp"

#include <cstdint>
#include <mutex>
#include <span>

namespace khaoz::vulkan {

/// The device's one pipeline cache. Vulkan synchronizes a cache internally for pipeline creation and data reads.
class pipeline_cache {
  public:
    pipeline_cache(const VolkDeviceTable& api, const VkDevice& device) : api_(api), device_(device) {}

    /// Null when the driver refused even an empty cache, and pipelines then compile without one.
    VkPipelineCache get_or_create();
    void seed(std::span<const uint8_t> bytes);
    struct data_size {
        uint64_t required{};
        uint64_t written{};
    };
    /// Writes the whole cache or nothing.
    data_size read(std::span<uint8_t> bytes);
    void clear() noexcept;

  private:
    VkResult create(std::span<const uint8_t> bytes);

    const VolkDeviceTable& api_;
    const VkDevice& device_;
    std::mutex mutex_;
    VkPipelineCache cache_{};
    bool attempted_{};
};

} // namespace khaoz::vulkan
