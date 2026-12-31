#pragma once

#include "gpu/vulkan/portability_subset.hpp"

#include <algorithm>
#include <iterator>
#include <optional>
#include <span>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::gpu::test {

class pipeline_executable_profile {
  public:
    enum class enumeration_case : uint8_t {
        ordinary,
        two_statistics,
        empty_properties,
        retry_loss,
        excess_fill,
        retry_statistic_loss,
        excess_statistic_fill
    };

    enum class statistics_mode : uint8_t { ordinary, empty, malformed };

    void request(bool feature) noexcept {
        next_enabled_ = true;
        next_feature_ = feature;
    }
    void begin_instance() noexcept {
        enabled_ = std::exchange(next_enabled_, false);
        feature_ = std::exchange(next_feature_, false);
        captured_ = VK_NULL_HANDLE;
        capture_enabled_ = false;
        scenario(enumeration_case::ordinary);
        loss_step_ = 0;
        float_value_.reset();
        mode_ = std::exchange(next_mode_, statistics_mode::ordinary);
    }
    void request_statistics(statistics_mode mode) noexcept {
        request(true);
        next_mode_ = mode;
    }
    void features(VkPhysicalDeviceFeatures2& result) const noexcept;

    template <class Query> VkResult extensions(uint32_t* count, VkExtensionProperties* entries, Query query) const {
        if (!enabled_)
            return query(count, entries);
        uint32_t native_count{};
        if (const auto status = query(&native_count, nullptr); status != VK_SUCCESS)
            return status;
        std::vector<VkExtensionProperties> available(native_count);
        if (native_count != 0) {
            if (const auto status = query(&native_count, available.data()); status != VK_SUCCESS)
                return status;
            available.resize(native_count);
        }
        if (std::ranges::none_of(available, [](const auto& entry) { return extension(entry.extensionName); })) {
            VkExtensionProperties extra{};
            std::ranges::copy(std::string_view{VK_KHR_PIPELINE_EXECUTABLE_PROPERTIES_EXTENSION_NAME},
                              extra.extensionName);
            extra.specVersion = 1;
            available.push_back(extra);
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

    template <class Create> VkResult create_device(const VkDeviceCreateInfo& desc, Create create) {
        const std::span extensions{desc.ppEnabledExtensionNames, desc.enabledExtensionCount};
        if (!enabled_ || std::ranges::none_of(extensions, extension))
            return create(&desc);
        if (!feature_)
            return VK_ERROR_FEATURE_NOT_PRESENT;
        auto* head = static_cast<const VkBaseInStructure*>(desc.pNext);
        vulkan::portability_subset_features portability_features;
        const bool portable = head != nullptr && head->sType == vulkan::portability_subset_features_type;
        if (portable) {
            portability_features = *as<vulkan::portability_subset_features>(head);
            head = head->pNext;
        }
        if (head == nullptr || head->sType != VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_2_FEATURES ||
            head->pNext == nullptr || head->pNext->sType != VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_3_FEATURES)
            return VK_ERROR_FEATURE_NOT_PRESENT;
        auto features12 = *as<VkPhysicalDeviceVulkan12Features>(head);
        auto features13 = *as<VkPhysicalDeviceVulkan13Features>(head->pNext);
        const auto* executable = static_cast<const VkBaseInStructure*>(features13.pNext);
        if (executable == nullptr ||
            executable->sType != VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PIPELINE_EXECUTABLE_PROPERTIES_FEATURES_KHR ||
            as<VkPhysicalDevicePipelineExecutablePropertiesFeaturesKHR>(executable)->pipelineExecutableInfo !=
                VK_TRUE ||
            executable->pNext != nullptr)
            return VK_ERROR_FEATURE_NOT_PRESENT;
        features13.pNext = nullptr;
        features12.pNext = &features13;
        portability_features.pNext = &features12;
        auto filtered = desc;
        filtered.pNext = portable ? static_cast<const void*>(&portability_features) : &features12;
        std::vector<const char*> native;
        std::ranges::copy_if(extensions, std::back_inserter(native), [](auto name) { return !extension(name); });
        filtered.enabledExtensionCount = static_cast<uint32_t>(native.size());
        filtered.ppEnabledExtensionNames = native.data();
        const auto status = create(&filtered);
        capture_enabled_ = status == VK_SUCCESS;
        return status;
    }

    VkResult create_graphics(PFN_vkCreateGraphicsPipelines create, VkDevice device, VkPipelineCache cache,
                             std::span<const VkGraphicsPipelineCreateInfo> infos,
                             const VkAllocationCallbacks* allocator, VkPipeline* result);
    void float_statistic(double value) noexcept { float_value_ = value; }
    void scenario(enumeration_case value) noexcept {
        scenario_ = value;
        retry_ = false;
    }
    void lose_at(uint32_t step) noexcept { loss_step_ = step; }
    VkPipeline captured() const noexcept { return captured_; }
    bool enabled() const noexcept { return enabled_; }
    VkResult properties(VkPipeline pipeline, uint32_t* count, VkPipelineExecutablePropertiesKHR* output);
    VkResult statistics(const VkPipelineExecutableInfoKHR& info, uint32_t* count,
                        VkPipelineExecutableStatisticKHR* output);

  private:
    static bool extension(std::string_view name) noexcept {
        return name == VK_KHR_PIPELINE_EXECUTABLE_PROPERTIES_EXTENSION_NAME;
    }
    template <class T> static const T* as(const VkBaseInStructure* node) {
        // The callers check the Vulkan pNext tags before accessing concrete feature structures.
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
        return reinterpret_cast<const T*>(node);
    }
    std::optional<double> float_value_;
    enumeration_case scenario_{};
    bool retry_{};
    uint32_t loss_step_{};
    VkPipeline captured_{};
    bool next_enabled_{};
    bool next_feature_{};
    bool enabled_{};
    bool feature_{};
    bool capture_enabled_{};
    statistics_mode next_mode_{};
    statistics_mode mode_{};
};

} // namespace khaoz::gpu::test
