#include "surface_admission.hpp"

#include <algorithm>
#include <cstring>
#include <limits>

namespace khaoz::vulkan {
namespace {

constexpr uint32_t no_family = std::numeric_limits<uint32_t>::max();

bool can_render(const VkQueueFamilyProperties& family) {
    constexpr VkQueueFlags required = VK_QUEUE_GRAPHICS_BIT | VK_QUEUE_COMPUTE_BIT;
    return (family.queueFlags & required) == required;
}

bool has_window_format(std::span<const VkSurfaceFormatKHR> formats) {
    return (formats.size() == 1 && formats.front().format == VK_FORMAT_UNDEFINED) ||
           std::ranges::any_of(formats, [](const auto& format) {
               return format.format == VK_FORMAT_B8G8R8A8_UNORM || format.format == VK_FORMAT_R8G8B8A8_UNORM;
           });
}

const char* present_fence_extension(const VolkInstanceTable& api, const surface_candidate& candidate) {
    const char* name{};
    if (candidate.completion.khr && has_extension(candidate.extensions, VK_KHR_SWAPCHAIN_MAINTENANCE_1_EXTENSION_NAME))
        name = VK_KHR_SWAPCHAIN_MAINTENANCE_1_EXTENSION_NAME;
    else if (candidate.completion.ext &&
             has_extension(candidate.extensions, VK_EXT_SWAPCHAIN_MAINTENANCE_1_EXTENSION_NAME))
        name = VK_EXT_SWAPCHAIN_MAINTENANCE_1_EXTENSION_NAME;
    if (name == nullptr)
        return nullptr;
    auto maintenance = info<VkPhysicalDeviceSwapchainMaintenance1FeaturesKHR>(
        VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_SWAPCHAIN_MAINTENANCE_1_FEATURES_KHR);
    auto features = info<VkPhysicalDeviceFeatures2>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_FEATURES_2);
    features.pNext = &maintenance;
    api.vkGetPhysicalDeviceFeatures2(candidate.adapter, &features);
    return maintenance.swapchainMaintenance1 != VK_FALSE ? name : nullptr;
}

surface_admission inspect_queues(const VolkInstanceTable& api, const surface_candidate& candidate) {
    surface_admission result{.graphics_family = no_family, .present_family = no_family};
    result.support.reserve(candidate.queues.size());
    uint32_t combined = no_family;
    for (uint32_t i = 0; i < candidate.queues.size(); ++i) {
        const auto& queue = candidate.queues[i];
        if (queue.queueCount == 0)
            continue;

        VkBool32 present{};
        check(api.vkGetPhysicalDeviceSurfaceSupportKHR(candidate.adapter, i, candidate.surface, &present),
              {"vkGetPhysicalDeviceSurfaceSupportKHR", "Could not query presentation support for the surface"});
        const bool graphics = can_render(queue);
        result.support.push_back({i, graphics, present != VK_FALSE});
        if (graphics && result.graphics_family == no_family)
            result.graphics_family = i;
        if (present == VK_FALSE)
            continue;

        if (result.present_family == no_family)
            result.present_family = i;
        if (graphics && combined == no_family)
            combined = i;
    }
    if (combined != no_family) {
        result.graphics_family = combined;
        result.present_family = combined;
    }
    if (result.graphics_family == no_family || result.present_family == no_family)
        result.reason = KHAOZ_GPU_REASON_WINDOW_PRESENT_QUEUE;
    return result;
}

} // namespace

bool has_extension(std::span<const VkExtensionProperties> extensions, const char* name) {
    return std::ranges::any_of(extensions,
                               [name](const auto& entry) { return std::strcmp(entry.extensionName, name) == 0; });
}

std::vector<const char*> window_instance_extensions(window_extension_request request,
                                                    std::span<const VkExtensionProperties> available) {
    std::vector<const char*> selected;
    for (const char* name : request.required) {
        if (!has_extension(available, name)) {
            khaoz_gpu_refusal details{};
            details.reason = gpu::abi_u32(KHAOZ_GPU_REASON_WINDOW_INSTANCE_EXTENSION);
            details.actual_kind = request.kind;
            details.invalid_value = std::strcmp(name, VK_KHR_SURFACE_EXTENSION_NAME) == 0 ? 1u : 2u;
            throw gpu::refusal_error{KHAOZ_ERROR_UNSUPPORTED, details, "A required Vulkan WSI extension is missing"};
        }
        if (std::ranges::none_of(selected, [name](const char* added) { return std::strcmp(name, added) == 0; }))
            selected.push_back(name);
    }
    return selected;
}

surface_admission inspect_surface(const VolkInstanceTable& api, const surface_candidate& candidate) {
    if (!has_extension(candidate.extensions, VK_KHR_SWAPCHAIN_EXTENSION_NAME))
        return {.reason = KHAOZ_GPU_REASON_WINDOW_SWAPCHAIN_EXTENSION};

    auto result = inspect_queues(api, candidate);
    if (result.reason != KHAOZ_GPU_REASON_NONE)
        return result;

    std::vector<VkSurfaceFormatKHR> formats;
    check(enumerate(formats,
                    [&](auto* count, auto* values) {
                        return api.vkGetPhysicalDeviceSurfaceFormatsKHR(candidate.adapter, candidate.surface, count,
                                                                        values);
                    }),
          {"vkGetPhysicalDeviceSurfaceFormatsKHR", "Could not query formats for the surface"});
    std::vector<VkPresentModeKHR> modes;
    check(enumerate(modes,
                    [&](auto* count, auto* values) {
                        return api.vkGetPhysicalDeviceSurfacePresentModesKHR(candidate.adapter, candidate.surface,
                                                                             count, values);
                    }),
          {"vkGetPhysicalDeviceSurfacePresentModesKHR", "Could not query present modes for the surface"});
    result.format_count = static_cast<uint32_t>(formats.size());
    result.mode_count = static_cast<uint32_t>(modes.size());
    if (!has_window_format(formats) || modes.empty())
        result.reason = KHAOZ_GPU_REASON_WINDOW_SURFACE_PROFILE;
    else if (candidate.completion.required) {
        result.fence_extension = present_fence_extension(api, candidate);
        if (result.fence_extension == nullptr)
            result.reason = KHAOZ_GPU_REASON_WINDOW_PRESENT_COMPLETION;
    }
    return result;
}

const char* surface_rejection(khaoz_gpu_reason reason) noexcept {
    switch (reason) {
    case KHAOZ_GPU_REASON_WINDOW_SWAPCHAIN_EXTENSION:
        return "VK_KHR_swapchain is required";
    case KHAOZ_GPU_REASON_WINDOW_PRESENT_QUEUE:
        return "No queue family presents to this surface";
    case KHAOZ_GPU_REASON_WINDOW_SURFACE_PROFILE:
        return "This surface needs a usable color format and present mode";
    case KHAOZ_GPU_REASON_WINDOW_PRESENT_COMPLETION:
        return "The window needs swapchain maintenance present fences";
    default:
        return nullptr;
    }
}

} // namespace khaoz::vulkan
