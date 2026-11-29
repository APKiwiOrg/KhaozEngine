#pragma once

#include "resource_layout.hpp"

#include <mutex>
#include <span>

namespace khaoz::vulkan {

struct descriptor_allocation {
    size_t pool_index;
    VkDescriptorSet set;
};

class descriptor_pools {
  public:
    descriptor_pools(const VolkDeviceTable& api, const VkDevice& device) : api_(api), device_(device) {}
    ~descriptor_pools();
    descriptor_pools(const descriptor_pools&) = delete;
    descriptor_pools& operator=(const descriptor_pools&) = delete;

    descriptor_allocation allocate(const resource_layout& layout, std::span<VkWriteDescriptorSet> writes = {});
    VkResult free(descriptor_allocation allocation, const descriptor_counts& counts) noexcept;
    void clear() noexcept;

  private:
    struct pool {
        VkDescriptorPool handle;
        descriptor_counts remaining;
        uint32_t remaining_sets;
        bool exhausted{};
    };

    descriptor_allocation allocate_set(const resource_layout& layout);
    void append_pool();
    VkResult allocate_from(pool& current, const resource_layout& layout, VkDescriptorSet& set);
    descriptor_allocation take(size_t index, const resource_layout& layout, VkDescriptorSet set);

    const VolkDeviceTable& api_;
    const VkDevice& device_;
    std::mutex mutex_;
    std::vector<pool> pools_;
    descriptor_counts largest_request_{};
    size_t outstanding_sets_{};
    size_t peak_sets_{};
};

} // namespace khaoz::vulkan
