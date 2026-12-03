#include "gpu_portability_profile.hpp"
#include "gpu/vulkan/portability_subset.hpp"

#include <algorithm>
#include <limits>
#include <span>
#include <string_view>
#include <utility>

namespace khaoz::gpu::test {

void portability_profile::request() { requested_ = true; }

void portability_profile::request_bias(bool supported) {
    request();
    next_bias_ = supported;
}

void portability_profile::begin_instance() {
    active_ = std::exchange(requested_, false);
    bias_ = std::exchange(next_bias_, std::nullopt);
    adapters_.clear();
    forward_bias_.store(true);
    sampler_bias_.store(std::numeric_limits<float>::quiet_NaN());
}

void portability_profile::apply(VkPhysicalDeviceProperties& properties) const {
    if (active_)
        properties.limits.maxVertexInputBindings = 32;
    if (bias_.value_or(false))
        properties.limits.maxSamplerLodBias = std::max(properties.limits.maxSamplerLodBias, 1.0f);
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

VkBool32 portability_profile::advertised_bias(const adapter_profile& adapter) const noexcept {
    return bias_.value_or(adapter.injected || adapter.driver_bias != VK_FALSE) ? VK_TRUE : VK_FALSE;
}

void portability_profile::apply(VkPhysicalDevice device, VkPhysicalDeviceFeatures2& features) {
    const auto adapter = std::ranges::find(adapters_, device, &adapter_profile::device);
    if (adapter == adapters_.end())
        return;
    for (auto* extension = static_cast<VkBaseOutStructure*>(features.pNext); extension != nullptr;
         extension = extension->pNext) {
        if (extension->sType != vulkan::portability_subset_features_type)
            continue;
        // The Vulkan pNext tag identifies the concrete feature structure.
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
        auto& feature = *reinterpret_cast<vulkan::portability_subset_features*>(extension);
        adapter->driver_bias = feature.samplerMipLodBias;
        feature.samplerMipLodBias = advertised_bias(*adapter);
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
    if (std::ranges::find(adapters_, device, &adapter_profile::device) == adapters_.end())
        adapters_.push_back({device, inject});
    if (inject) {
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
                                            VkDevice* result) {
    const auto adapter = std::ranges::find(adapters_, physical, &adapter_profile::device);
    if (adapter == adapters_.end())
        return create(physical, desc, allocator, result);

    const std::span requested_extensions{desc->ppEnabledExtensionNames, desc->enabledExtensionCount};
    const auto is_portability = [](const char* name) {
        return std::string_view{name} == vulkan::portability_subset_extension;
    };
    if (std::ranges::none_of(requested_extensions, is_portability))
        return VK_ERROR_EXTENSION_NOT_PRESENT;

    auto adjusted = *desc;
    const auto* head = static_cast<const VkBaseInStructure*>(adjusted.pNext);
    if (head == nullptr || head->sType != vulkan::portability_subset_features_type)
        return VK_ERROR_FEATURE_NOT_PRESENT;
    const auto* feature = static_cast<const vulkan::portability_subset_features*>(adjusted.pNext);
    if (feature->samplerMipLodBias != advertised_bias(*adapter))
        return VK_ERROR_FEATURE_NOT_PRESENT;

    if (!adapter->injected) {
        auto native_features = *feature;
        native_features.samplerMipLodBias = feature->samplerMipLodBias & adapter->driver_bias;
        forward_bias_.store(native_features.samplerMipLodBias != VK_FALSE);
        adjusted.pNext = &native_features;
        return create(physical, &adjusted, allocator, result);
    }
    if (feature->constantAlphaColorBlendFactors || feature->events || feature->imageViewFormatReinterpretation ||
        feature->imageViewFormatSwizzle || feature->imageView2DOn3DImage || feature->multisampleArrayImage ||
        feature->mutableComparisonSamplers || feature->pointPolygons || feature->separateStencilMaskRef ||
        feature->shaderSampleRateInterpolationFunctions || feature->tessellationIsolines ||
        feature->tessellationPointMode || feature->triangleFans || feature->vertexAttributeAccessBeyondStride)
        return VK_ERROR_FEATURE_NOT_PRESENT;
    adjusted.pNext = head->pNext;
    std::vector<const char*> extensions;
    for (const auto* name : requested_extensions) {
        if (!is_portability(name))
            extensions.push_back(name);
    }
    adjusted.ppEnabledExtensionNames = extensions.data();
    adjusted.enabledExtensionCount = static_cast<uint32_t>(extensions.size());
    return create(physical, &adjusted, allocator, result);
}

VkSamplerCreateInfo portability_profile::observe_sampler(const VkSamplerCreateInfo& desc) noexcept {
    sampler_bias_.store(desc.mipLodBias);
    auto forwarded = desc;
    if (!forward_bias_.load())
        forwarded.mipLodBias = 0;
    return forwarded;
}

} // namespace khaoz::gpu::test
