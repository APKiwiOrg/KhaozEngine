#include "descriptor_pools.hpp"

#include <algorithm>
#include <limits>
#include <utility>

namespace khaoz::vulkan {

descriptor_pools::~descriptor_pools() { clear(); }

void descriptor_pools::append_pool() {
    const auto sets = static_cast<uint32_t>(std::clamp(peak_sets_, size_t{8}, size_t{1024}));
    descriptor_counts capacity{};
    std::vector<VkDescriptorPoolSize> sizes;
    for (size_t i = 0; i < capacity.size(); ++i) {
        const auto total = uint64_t{largest_request_[i]} * sets;
        capacity[i] = static_cast<uint32_t>(std::min<uint64_t>(total, std::numeric_limits<uint32_t>::max()));
        if (capacity[i] != 0)
            sizes.push_back({descriptor_types[i], capacity[i]});
    }
    auto desc = info<VkDescriptorPoolCreateInfo>(VK_STRUCTURE_TYPE_DESCRIPTOR_POOL_CREATE_INFO);
    desc.flags = VK_DESCRIPTOR_POOL_CREATE_FREE_DESCRIPTOR_SET_BIT;
    desc.maxSets = sets;
    desc.poolSizeCount = static_cast<uint32_t>(sizes.size());
    desc.pPoolSizes = sizes.data();
    auto& current = pools_.emplace_back(pool{VK_NULL_HANDLE, capacity, sets});
    try {
        check(api_.vkCreateDescriptorPool(device_, &desc, nullptr, &current.handle),
              {"vkCreateDescriptorPool", "Could not create the descriptor pool"}, KHAOZ_GPU_REASON_DESCRIPTOR_POOL);
    } catch (...) {
        pools_.pop_back();
        throw;
    }
}

VkResult descriptor_pools::allocate_from(pool& current, const resource_layout& layout, VkDescriptorSet& set) {
    auto desc = info<VkDescriptorSetAllocateInfo>(VK_STRUCTURE_TYPE_DESCRIPTOR_SET_ALLOCATE_INFO);
    desc.descriptorPool = current.handle;
    desc.descriptorSetCount = 1;
    desc.pSetLayouts = &layout.handle;
    return api_.vkAllocateDescriptorSets(device_, &desc, &set);
}

size_t descriptor_pools::take(size_t index, const resource_layout& layout) {
    auto& current = pools_[index];
    for (size_t i = 0; i < layout.counts.size(); ++i)
        current.remaining[i] -= layout.counts[i];
    --current.remaining_sets;
    peak_sets_ = std::max(peak_sets_, ++outstanding_sets_);
    return index;
}

std::unique_ptr<descriptor_allocation> descriptor_pools::allocate(const resource_layout& layout,
                                                                  std::span<VkWriteDescriptorSet> writes) {
    auto allocation = std::make_unique<descriptor_allocation>();
    allocation->counts = layout.counts;
    descriptor_allocation* freed{};
    try {
        std::lock_guard lock(mutex_);
        freed = free_pending_locked();
        allocation->pool_index = allocate_set(layout, allocation->set);
        for (auto& write : writes)
            write.dstSet = allocation->set;
        if (!writes.empty())
            api_.vkUpdateDescriptorSets(device_, static_cast<uint32_t>(writes.size()), writes.data(), 0, nullptr);
    } catch (...) {
        report_frees(freed);
        throw;
    }
    report_frees(freed);
    return allocation;
}

size_t descriptor_pools::allocate_set(const resource_layout& layout, VkDescriptorSet& set) {
    for (size_t i = 0; i < layout.counts.size(); ++i)
        largest_request_[i] = std::max(largest_request_[i], layout.counts[i]);

    for (size_t index = 0; index < pools_.size(); ++index) {
        auto& current = pools_[index];
        if (current.exhausted || current.remaining_sets == 0 ||
            !std::ranges::equal(layout.counts, current.remaining, std::less_equal{}))
            continue;
        const auto result = allocate_from(current, layout, set);
        if (result == VK_ERROR_FRAGMENTED_POOL || result == VK_ERROR_OUT_OF_POOL_MEMORY) {
            current.exhausted = true;
            continue;
        }
        check(result, {"vkAllocateDescriptorSets", "Could not allocate the descriptor set"},
              KHAOZ_GPU_REASON_DESCRIPTOR_ALLOCATE);
        return take(index, layout);
    }

    append_pool();
    auto& current = pools_.back();
    const auto result = allocate_from(current, layout, set);
    if (result != VK_SUCCESS) {
        api_.vkDestroyDescriptorPool(device_, current.handle, nullptr);
        pools_.pop_back();
        check(result, {"vkAllocateDescriptorSets", "Could not allocate the descriptor set"},
              KHAOZ_GPU_REASON_DESCRIPTOR_ALLOCATE);
    }
    return take(pools_.size() - 1, layout);
}

void descriptor_pools::free(std::unique_ptr<descriptor_allocation> allocation) noexcept {
    std::unique_lock lock(mutex_, std::try_to_lock);
    if (!lock) {
        // Bounded retirement can return descriptors while the pool gate is held.
        auto* entry = allocation.release();
        auto* head = pending_.load(std::memory_order_relaxed);
        do {
            entry->next = head;
        } while (!pending_.compare_exchange_weak(head, entry, std::memory_order_release, std::memory_order_relaxed));
        return;
    }
    const auto result = free_now(*allocation);
    lock.unlock();
    if (result != VK_SUCCESS && diagnostics_.report_failure != nullptr)
        diagnostics_.report_failure(diagnostics_.context, result);
}

void descriptor_pools::retry_pending() noexcept {
    if (!has_pending())
        return;
    std::unique_lock lock(mutex_, std::try_to_lock);
    if (!lock)
        return;
    auto batch = free_pending_locked();
    lock.unlock();
    report_frees(batch);
}

descriptor_allocation* descriptor_pools::free_pending_locked() noexcept {
    if (!has_pending())
        return nullptr;
    auto* batch = pending_.exchange(nullptr, std::memory_order_acquire);
    for (auto* entry = batch; entry != nullptr; entry = entry->next)
        entry->free_result = free_now(*entry);
    return batch;
}

void descriptor_pools::report_frees(descriptor_allocation* batch) const noexcept {
    while (batch != nullptr) {
        const std::unique_ptr<descriptor_allocation> entry{batch};
        batch = entry->next;
        if (entry->free_result != VK_SUCCESS && diagnostics_.report_failure != nullptr)
            diagnostics_.report_failure(diagnostics_.context, entry->free_result);
    }
}

VkResult descriptor_pools::free_now(const descriptor_allocation& allocation) noexcept {
    auto& current = pools_[allocation.pool_index];
    const auto result = api_.vkFreeDescriptorSets(device_, current.handle, 1, &allocation.set);
    if (result != VK_SUCCESS) {
        current.exhausted = true;
        return result;
    }
    for (size_t i = 0; i < allocation.counts.size(); ++i)
        current.remaining[i] += allocation.counts[i];
    ++current.remaining_sets;
    current.exhausted = false;
    --outstanding_sets_;
    return VK_SUCCESS;
}

void descriptor_pools::clear() noexcept {
    descriptor_allocation* freed{};
    {
        std::lock_guard lock(mutex_);
        freed = free_pending_locked();
        for (const auto& current : pools_)
            api_.vkDestroyDescriptorPool(device_, current.handle, nullptr);
        pools_.clear();
        largest_request_ = {};
        outstanding_sets_ = peak_sets_ = 0;
    }
    report_frees(freed);
}

} // namespace khaoz::vulkan
