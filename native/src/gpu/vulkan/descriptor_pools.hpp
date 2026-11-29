#pragma once

#include "resource_layout.hpp"

#include <atomic>
#include <memory>
#include <mutex>
#include <span>

namespace khaoz::vulkan {

struct descriptor_allocation {
    size_t pool_index{};
    VkDescriptorSet set{};
    descriptor_counts counts{};
    VkResult free_result{};
    std::unique_ptr<descriptor_allocation> next;
};

struct descriptor_free_diagnostics {
    void* context{};
    void (*report_failure)(void*, VkResult) noexcept {};
};

class descriptor_pools {
  public:
    descriptor_pools(const VolkDeviceTable& api, const VkDevice& device, descriptor_free_diagnostics diagnostics = {})
        : api_(api), device_(device), diagnostics_(diagnostics) {}
    ~descriptor_pools();
    descriptor_pools(const descriptor_pools&) = delete;
    descriptor_pools& operator=(const descriptor_pools&) = delete;

    std::unique_ptr<descriptor_allocation> allocate(const resource_layout& layout,
                                                    std::span<VkWriteDescriptorSet> writes = {});
    void free(std::unique_ptr<descriptor_allocation> allocation) noexcept;
    void retry_pending() noexcept;
    void clear() noexcept;

  private:
    struct pool {
        VkDescriptorPool handle;
        descriptor_counts remaining;
        uint32_t remaining_sets;
        bool exhausted{};
    };

    size_t allocate_set(const resource_layout& layout, VkDescriptorSet& set);
    void append_pool();
    VkResult allocate_from(pool& current, const resource_layout& layout, VkDescriptorSet& set);
    size_t take(size_t index, const resource_layout& layout);
    VkResult free_now(const descriptor_allocation& allocation) noexcept;
    bool has_pending() const noexcept { return has_pending_.load(std::memory_order_acquire); }
    std::unique_ptr<descriptor_allocation> free_pending_locked() noexcept;
    void report_frees(std::unique_ptr<descriptor_allocation> batch) const noexcept;

    const VolkDeviceTable& api_;
    const VkDevice& device_;
    descriptor_free_diagnostics diagnostics_;
    std::mutex mutex_;
    std::mutex pending_mutex_;
    std::unique_ptr<descriptor_allocation> pending_;
    std::atomic_bool has_pending_{};
    std::vector<pool> pools_;
    descriptor_counts largest_request_{};
    size_t outstanding_sets_{};
    size_t peak_sets_{};
};

} // namespace khaoz::vulkan
