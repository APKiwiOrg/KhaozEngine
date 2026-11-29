#include "descriptor_pools.hpp"

#include <algorithm>
#include <limits>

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
              "Could not create the descriptor pool", KHAOZ_GPU_REASON_DESCRIPTOR_POOL);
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

descriptor_allocation descriptor_pools::take(size_t index, const resource_layout& layout, VkDescriptorSet set) {
    auto& current = pools_[index];
    for (size_t i = 0; i < layout.counts.size(); ++i)
        current.remaining[i] -= layout.counts[i];
    --current.remaining_sets;
    peak_sets_ = std::max(peak_sets_, ++outstanding_sets_);
    return {index, set};
}

descriptor_allocation descriptor_pools::allocate(const resource_layout& layout,
                                                 std::span<VkWriteDescriptorSet> writes) {
    std::lock_guard lock(mutex_);
    const auto allocation = allocate_set(layout);
    for (auto& write : writes)
        write.dstSet = allocation.set;
    if (!writes.empty())
        api_.vkUpdateDescriptorSets(device_, static_cast<uint32_t>(writes.size()), writes.data(), 0, nullptr);
    return allocation;
}

descriptor_allocation descriptor_pools::allocate_set(const resource_layout& layout) {
    for (size_t i = 0; i < layout.counts.size(); ++i)
        largest_request_[i] = std::max(largest_request_[i], layout.counts[i]);

    VkDescriptorSet set{};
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
        check(result, "Could not allocate the descriptor set", KHAOZ_GPU_REASON_DESCRIPTOR_ALLOCATE);
        return take(index, layout, set);
    }

    append_pool();
    auto& current = pools_.back();
    const auto result = allocate_from(current, layout, set);
    if (result != VK_SUCCESS) {
        api_.vkDestroyDescriptorPool(device_, current.handle, nullptr);
        pools_.pop_back();
        check(result, "Could not allocate the descriptor set", KHAOZ_GPU_REASON_DESCRIPTOR_ALLOCATE);
    }
    return take(pools_.size() - 1, layout, set);
}

VkResult descriptor_pools::free(descriptor_allocation allocation, const descriptor_counts& counts) noexcept {
    std::lock_guard lock(mutex_);
    auto& current = pools_[allocation.pool_index];
    const auto result = api_.vkFreeDescriptorSets(device_, current.handle, 1, &allocation.set);
    if (result != VK_SUCCESS) {
        current.exhausted = true;
        return result;
    }
    for (size_t i = 0; i < counts.size(); ++i)
        current.remaining[i] += counts[i];
    ++current.remaining_sets;
    current.exhausted = false;
    --outstanding_sets_;
    return VK_SUCCESS;
}

void descriptor_pools::clear() noexcept {
    std::lock_guard lock(mutex_);
    for (const auto& current : pools_)
        api_.vkDestroyDescriptorPool(device_, current.handle, nullptr);
    pools_.clear();
    largest_request_ = {};
    outstanding_sets_ = peak_sets_ = 0;
}

} // namespace khaoz::vulkan
