#pragma once

#include "gpu_wait_system_loader.hpp"

#include <vulkan/vulkan.h>

#include <algorithm>
#include <array>
#include <cstdint>
#include <cstdlib>
#include <new>
#include <string_view>
#include <vector>

namespace khaoz::gpu::test {

/// Forwards to the system driver and hides everything that offers present fences.
class hidden_present_fences {
  public:
    static bool requested() {
        const auto* value = std::getenv("KE_GPU_FIXTURE_NO_PRESENT_FENCES");
        return value != nullptr && std::string_view{value} == "1";
    }

    static PFN_vkVoidFunction dispatch(const wait_system_loader& system, VkInstance instance, const char* name) {
        driver = &system;
        const std::string_view symbol{name};
        if (symbol == "vkEnumerateInstanceExtensionProperties")
            return erase(instance_extensions);
        if (symbol == "vkEnumerateDeviceExtensionProperties")
            return erase(device_extensions);
        if (symbol == "vkGetPhysicalDeviceFeatures2")
            return erase(features);
        return system.instance(instance, name);
    }

  private:
    static inline const wait_system_loader* driver{};
    static constexpr std::array<std::string_view, 4> hidden{
        VK_KHR_SURFACE_MAINTENANCE_1_EXTENSION_NAME, VK_EXT_SURFACE_MAINTENANCE_1_EXTENSION_NAME,
        VK_KHR_SWAPCHAIN_MAINTENANCE_1_EXTENSION_NAME, VK_EXT_SWAPCHAIN_MAINTENANCE_1_EXTENSION_NAME};

    template <class F> static PFN_vkVoidFunction erase(F command) {
        // Vulkan dispatch returns erased function pointers for the named Vulkan signatures.
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
        return reinterpret_cast<PFN_vkVoidFunction>(command);
    }

    static VkResult visible(auto query, uint32_t* count, VkExtensionProperties* entries) {
        uint32_t length{};
        auto status = query(&length, nullptr);
        if (status != VK_SUCCESS)
            return status;
        std::vector<VkExtensionProperties> offered;
        try {
            offered.resize(length);
        } catch (const std::bad_alloc&) {
            return VK_ERROR_OUT_OF_HOST_MEMORY;
        }
        status = query(&length, offered.data());
        if (status != VK_SUCCESS)
            return status;
        offered.resize(length);
        std::erase_if(offered, [](const auto& entry) {
            return std::ranges::find(hidden, std::string_view{entry.extensionName}) != hidden.end();
        });
        const auto available = static_cast<uint32_t>(offered.size());
        if (entries == nullptr) {
            *count = available;
            return VK_SUCCESS;
        }
        *count = std::min(*count, available);
        std::copy_n(offered.begin(), *count, entries);
        return *count < available ? VK_INCOMPLETE : VK_SUCCESS;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL instance_extensions(const char* layer, uint32_t* count,
                                                              VkExtensionProperties* entries) {
        const auto query =
            driver->symbol<PFN_vkEnumerateInstanceExtensionProperties>("vkEnumerateInstanceExtensionProperties");
        return visible([&](uint32_t* length, VkExtensionProperties* data) { return query(layer, length, data); }, count,
                       entries);
    }

    static VKAPI_ATTR VkResult VKAPI_CALL device_extensions(VkPhysicalDevice device, const char* layer, uint32_t* count,
                                                            VkExtensionProperties* entries) {
        const auto query =
            driver->symbol<PFN_vkEnumerateDeviceExtensionProperties>("vkEnumerateDeviceExtensionProperties");
        return visible(
            [&](uint32_t* length, VkExtensionProperties* data) { return query(device, layer, length, data); }, count,
            entries);
    }

    static VKAPI_ATTR void VKAPI_CALL features(VkPhysicalDevice device, VkPhysicalDeviceFeatures2* result) {
        driver->symbol<PFN_vkGetPhysicalDeviceFeatures2>("vkGetPhysicalDeviceFeatures2")(device, result);
        for (auto* entry = static_cast<VkBaseOutStructure*>(result->pNext); entry != nullptr; entry = entry->pNext) {
            if (entry->sType == VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_SWAPCHAIN_MAINTENANCE_1_FEATURES_KHR) {
                // Vulkan pNext headers identify the concrete structure before it is accessed.
                // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
                reinterpret_cast<VkPhysicalDeviceSwapchainMaintenance1FeaturesKHR*>(entry)->swapchainMaintenance1 =
                    VK_FALSE;
            }
        }
    }
};

} // namespace khaoz::gpu::test
