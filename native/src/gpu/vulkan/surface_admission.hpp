#pragma once

#include "gpu/presentation/window_host.hpp"
#include "vulkan.hpp"

#include <span>

namespace khaoz::vulkan {

struct present_fence_support {
    bool requested{};
    bool khr{};
    bool ext{};
};

struct surface_candidate {
    VkPhysicalDevice adapter;
    VkSurfaceKHR surface;
    std::span<const VkQueueFamilyProperties> queues;
    std::span<const VkExtensionProperties> extensions;
    present_fence_support completion{};
};

struct queue_surface_support {
    uint32_t family;
    bool graphics_compute;
    bool presents;
};

struct surface_admission {
    khaoz_gpu_reason reason{KHAOZ_GPU_REASON_NONE};
    uint32_t graphics_family{};
    uint32_t present_family{};
    std::vector<queue_surface_support> support{};
    uint32_t format_count{};
    uint32_t mode_count{};
    const char* fence_extension{};
};

struct window_extension_request {
    uint32_t kind{};
    std::span<const char* const> required;
};

std::vector<const char*> window_instance_extensions(window_extension_request,
                                                    std::span<const VkExtensionProperties> available);
surface_admission inspect_surface(const VolkInstanceTable&, const surface_candidate&);
const char* surface_rejection(khaoz_gpu_reason) noexcept;

bool has_extension(std::span<const VkExtensionProperties>, const char* name);

} // namespace khaoz::vulkan
