#include "device.hpp"

#include <algorithm>
#include <cstring>
#include <string_view>

namespace khaoz::vulkan {
namespace {

bool contains(std::string_view text, std::string_view part) {
    const auto lower = [](char value) {
        return value >= 'A' && value <= 'Z' ? static_cast<char>(value + ('a' - 'A')) : value;
    };
    return part.empty() ||
           !std::ranges::search(text, part, [&](char left, char right) { return lower(left) == lower(right); }).empty();
}

bool supports_transfer_profile(const VolkInstanceTable& api, VkPhysicalDevice physical) {
    auto features13 = info<VkPhysicalDeviceVulkan13Features>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_3_FEATURES);
    auto features12 = info<VkPhysicalDeviceVulkan12Features>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_2_FEATURES);
    auto features = info<VkPhysicalDeviceFeatures2>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_FEATURES_2);
    features.pNext = &features12;
    features12.pNext = &features13;
    api.vkGetPhysicalDeviceFeatures2(physical, &features);

    VkPhysicalDeviceMemoryProperties memory{};
    api.vkGetPhysicalDeviceMemoryProperties(physical, &memory);
    const auto types = std::span{memory.memoryTypes}.first(memory.memoryTypeCount);
    return features12.timelineSemaphore && features13.synchronization2 &&
           std::ranges::any_of(
               types, [](const auto& type) { return (type.propertyFlags & VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT) != 0; });
}

} // namespace

void device::select_adapter(const char* name) {
    std::vector<VkPhysicalDevice> adapters;
    check(enumerate(adapters,
                    [&](auto* count, auto* devices) {
                        return instance_api_.vkEnumeratePhysicalDevices(instance_, count, devices);
                    }),
          "Could not enumerate GPU adapters");
    if (adapters.empty()) {
        gpu::refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_NO_DRIVER, "The loader found no GPU adapters");
    }

    const std::string_view requested = name != nullptr ? name : "";
    for (VkPhysicalDevice candidate : adapters) {
        VkPhysicalDeviceProperties properties{};
        instance_api_.vkGetPhysicalDeviceProperties(candidate, &properties);
        if (properties.apiVersion < api_version || !supports_transfer_profile(instance_api_, candidate))
            continue;

        VkPhysicalDeviceDriverProperties driver{
            .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_DRIVER_PROPERTIES,
            .pNext = nullptr,
            .driverID = VK_DRIVER_ID_MAX_ENUM,
            .driverName = {},
            .driverInfo = {},
            .conformanceVersion = {},
        };
        auto extended = info<VkPhysicalDeviceProperties2>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PROPERTIES_2);
        extended.pNext = &driver;
        instance_api_.vkGetPhysicalDeviceProperties2(candidate, &extended);
        const bool llvmpipe = driver.driverID == VK_DRIVER_ID_MESA_LLVMPIPE;
        if (requested == "llvmpipe" ? !llvmpipe : !contains(properties.deviceName, requested))
            continue;

        uint32_t count{};
        instance_api_.vkGetPhysicalDeviceQueueFamilyProperties(candidate, &count, nullptr);
        std::vector<VkQueueFamilyProperties> queues(count);
        instance_api_.vkGetPhysicalDeviceQueueFamilyProperties(candidate, &count, queues.data());
        queues.resize(count);
        const auto graphics = std::ranges::find_if(queues, [](const auto& family) {
            return family.queueCount != 0 && (family.queueFlags & VK_QUEUE_GRAPHICS_BIT) != 0;
        });
        if (graphics == queues.end())
            continue;

        std::vector<VkExtensionProperties> extensions;
        check(enumerate(extensions,
                        [&](auto* size, auto* entries) {
                            return instance_api_.vkEnumerateDeviceExtensionProperties(candidate, nullptr, size,
                                                                                      entries);
                        }),
              "Could not enumerate device extensions");
        const bool subset = std::ranges::any_of(extensions, [](const auto& extension) {
            return std::strcmp(extension.extensionName, "VK_KHR_portability_subset") == 0;
        });
        physical = {candidate, properties, static_cast<uint32_t>(graphics - queues.begin()), llvmpipe, subset};
        return;
    }
    gpu::refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_ADAPTER, "No eligible GPU adapter matches the request");
}

} // namespace khaoz::vulkan
