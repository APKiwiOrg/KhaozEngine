#include "resource_layout.hpp"

#include <algorithm>
#include <utility>

namespace khaoz::vulkan {
namespace {

descriptor_counts count_descriptors(const std::vector<layout_binding>& bindings) {
    descriptor_counts counts{};
    for (const auto& binding : bindings) {
        const auto type = std::ranges::find(descriptor_types, binding.type);
        counts.at(static_cast<size_t>(type - descriptor_types.begin()))++;
    }
    return counts;
}

} // namespace

resource_layout::resource_layout(const VolkDeviceTable& api, VkDevice device, std::vector<layout_binding> elements)
    : bindings(std::move(elements)), counts(count_descriptors(bindings)), api_(api), device_(device) {
    std::vector<VkDescriptorSetLayoutBinding> native;
    native.reserve(bindings.size());
    for (const auto& binding : bindings)
        native.push_back({static_cast<uint32_t>(native.size()), binding.type, 1, binding.stages, nullptr});

    auto desc = info<VkDescriptorSetLayoutCreateInfo>(VK_STRUCTURE_TYPE_DESCRIPTOR_SET_LAYOUT_CREATE_INFO);
    desc.bindingCount = static_cast<uint32_t>(native.size());
    desc.pBindings = native.data();
    auto support = info<VkDescriptorSetLayoutSupport>(VK_STRUCTURE_TYPE_DESCRIPTOR_SET_LAYOUT_SUPPORT);
    api_.vkGetDescriptorSetLayoutSupport(device_, &desc, &support);
    if (support.supported == VK_FALSE)
        gpu::refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED,
                    "The adapter cannot create the descriptor set layout");
    check(api_.vkCreateDescriptorSetLayout(device_, &desc, nullptr, &handle),
          {"vkCreateDescriptorSetLayout", "Could not create the descriptor set layout"},
          KHAOZ_GPU_REASON_DESCRIPTOR_LAYOUT);
}

resource_layout::~resource_layout() { api_.vkDestroyDescriptorSetLayout(device_, handle, nullptr); }

uint32_t resource_layout::declared_dynamic_count() const noexcept {
    return static_cast<uint32_t>(std::ranges::count_if(bindings, &layout_binding::caller_offset));
}

bool resource_layout::writes_storage() const noexcept {
    return counts[5] != 0 || std::ranges::any_of(bindings, &layout_binding::writable);
}

std::shared_ptr<resource_layout> resource_layout_cache::get_or_create(std::vector<layout_binding> bindings) {
    std::lock_guard lock(mutex_);
    auto [entry, inserted] = layouts_.try_emplace(bindings);
    if (inserted) {
        try {
            entry->second = std::make_shared<resource_layout>(api_, device_, std::move(bindings));
        } catch (...) {
            layouts_.erase(entry);
            throw;
        }
    }
    return entry->second;
}

void resource_layout_cache::clear() noexcept {
    std::lock_guard lock(mutex_);
    layouts_.clear();
}

} // namespace khaoz::vulkan
