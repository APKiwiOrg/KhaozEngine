#include "gpu_portability_profile.hpp"
#include "gpu/vulkan/portability_subset.hpp"

#include <algorithm>
#include <span>
#include <string_view>
#include <utility>

namespace khaoz::gpu::test {

void portability_profile::request() { requested_ = true; }

void portability_profile::begin_instance() {
    active_ = std::exchange(requested_, false);
    injected_.clear();
}

void portability_profile::apply(VkPhysicalDeviceProperties& properties) const {
    if (active_)
        properties.limits.maxVertexInputBindings = 32;
}

void portability_profile::apply(VkPhysicalDeviceProperties2& properties) const {
    if (!active_)
        return;
    for (auto* extension = static_cast<VkBaseOutStructure*>(properties.pNext); extension != nullptr;
         extension = extension->pNext) {
        if (extension->sType != vulkan::portability_subset_properties_type)
            continue;
        // The Vulkan pNext tag identifies the concrete property structure.
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
        reinterpret_cast<vulkan::portability_subset_properties*>(extension)->min_vertex_input_binding_stride_alignment =
            8;
    }
}

void portability_profile::apply(VkPhysicalDevice device, VkPhysicalDeviceFeatures2& features) const {
    if (std::ranges::find(injected_, device) == injected_.end())
        return;
    for (auto* extension = static_cast<VkBaseOutStructure*>(features.pNext); extension != nullptr;
         extension = extension->pNext) {
        if (extension->sType != vulkan::portability_subset_features_type)
            continue;
        // The Vulkan pNext tag identifies the concrete feature structure.
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
        reinterpret_cast<vulkan::portability_subset_features*>(extension)->samplerMipLodBias = VK_TRUE;
    }
}

VkResult portability_profile::extensions(PFN_vkEnumerateDeviceExtensionProperties query, VkPhysicalDevice device,
                                         const char* layer, uint32_t* count, VkExtensionProperties* entries) {
    if (!active_ || layer != nullptr)
        return query(device, layer, count, entries);

    uint32_t underlying_count{};
    auto status = query(device, nullptr, &underlying_count, nullptr);
    if (status != VK_SUCCESS)
        return status;
    std::vector<VkExtensionProperties> available(underlying_count);
    if (underlying_count != 0) {
        status = query(device, nullptr, &underlying_count, available.data());
        if (status != VK_SUCCESS)
            return status;
        available.resize(underlying_count);
    }
    const bool inject = std::ranges::none_of(available, [](const auto& entry) {
        return std::string_view{entry.extensionName} == vulkan::portability_subset_extension;
    });
    if (inject) {
        if (std::ranges::find(injected_, device) == injected_.end())
            injected_.push_back(device);
        VkExtensionProperties extension{};
        std::ranges::copy(vulkan::portability_subset_extension, extension.extensionName);
        extension.specVersion = 1;
        available.push_back(extension);
    }
    const auto total = static_cast<uint32_t>(available.size());
    if (entries == nullptr) {
        *count = total;
        return VK_SUCCESS;
    }
    *count = std::min(*count, total);
    std::ranges::copy_n(available.begin(), *count, entries);
    return *count == total ? VK_SUCCESS : VK_INCOMPLETE;
}

VkResult portability_profile::create_device(PFN_vkCreateDevice create, VkPhysicalDevice physical,
                                            const VkDeviceCreateInfo* desc, const VkAllocationCallbacks* allocator,
                                            VkDevice* result) const {
    if (std::ranges::find(injected_, physical) == injected_.end())
        return create(physical, desc, allocator, result);

    auto adjusted = *desc;
    const auto* head = static_cast<const VkBaseInStructure*>(adjusted.pNext);
    if (head != nullptr && head->sType == vulkan::portability_subset_features_type)
        adjusted.pNext = head->pNext;
    std::vector<const char*> extensions;
    for (const auto* name : std::span{desc->ppEnabledExtensionNames, desc->enabledExtensionCount}) {
        if (std::string_view{name} != vulkan::portability_subset_extension)
            extensions.push_back(name);
    }
    adjusted.ppEnabledExtensionNames = extensions.data();
    adjusted.enabledExtensionCount = static_cast<uint32_t>(extensions.size());
    return create(physical, &adjusted, allocator, result);
}

} // namespace khaoz::gpu::test
