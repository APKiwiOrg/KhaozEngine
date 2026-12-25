#include "swapchain_generation.hpp"

#include "device.hpp"

#include <algorithm>
#include <array>
#include <limits>
#include <utility>

namespace khaoz::vulkan {
namespace {

using gpu::abi_u32;

struct window_format {
    VkSurfaceFormatKHR surface;
    uint32_t engine;
};

window_format choose_format(std::span<const VkSurfaceFormatKHR> formats, std::optional<uint32_t> stable) {
    constexpr VkSurfaceFormatKHR preferred{VK_FORMAT_B8G8R8A8_UNORM, VK_COLOR_SPACE_SRGB_NONLINEAR_KHR};
    constexpr uint32_t bgra = KHAOZ_GPU_FORMAT_BGRA8_UNORM;
    constexpr uint32_t rgba = KHAOZ_GPU_FORMAT_RGBA8_UNORM;
    const bool keep_rgba = stable == rgba;
    if (formats.size() == 1 && formats.front().format == VK_FORMAT_UNDEFINED)
        return keep_rgba ? window_format{{VK_FORMAT_R8G8B8A8_UNORM, preferred.colorSpace}, rgba}
                         : window_format{preferred, bgra};
    const auto exact = std::ranges::find_if(formats, [&](const auto& format) {
        return format.format == preferred.format && format.colorSpace == preferred.colorSpace;
    });
    if (!keep_rgba && exact != formats.end())
        return {*exact, bgra};
    const auto linear = std::ranges::find(formats, preferred.format, &VkSurfaceFormatKHR::format);
    if (!keep_rgba && linear != formats.end())
        return {*linear, bgra};
    const auto linear_rgba = std::ranges::find(formats, VK_FORMAT_R8G8B8A8_UNORM, &VkSurfaceFormatKHR::format);
    if (stable != bgra && linear_rgba != formats.end())
        return {*linear_rgba, rgba};
    gpu::refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_WINDOW_SURFACE_PROFILE,
                "The swapchain needs a supported color format");
}

VkPresentModeKHR choose_mode(std::span<const VkPresentModeKHR> modes, bool vsync) {
    constexpr std::array synchronized{VK_PRESENT_MODE_FIFO_RELAXED_KHR, VK_PRESENT_MODE_FIFO_KHR};
    constexpr std::array unsynchronized{VK_PRESENT_MODE_MAILBOX_KHR, VK_PRESENT_MODE_IMMEDIATE_KHR,
                                        VK_PRESENT_MODE_FIFO_KHR};
    const auto candidates =
        vsync ? std::span<const VkPresentModeKHR>{synchronized} : std::span<const VkPresentModeKHR>{unsynchronized};
    for (const auto mode : candidates) {
        if (std::ranges::find(modes, mode) != modes.end())
            return mode;
    }
    gpu::refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_WINDOW_SURFACE_PROFILE,
                "The swapchain needs a supported present mode");
}

VkCompositeAlphaFlagBitsKHR choose_alpha(VkCompositeAlphaFlagsKHR flags) {
    for (const auto alpha : {VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR, VK_COMPOSITE_ALPHA_PRE_MULTIPLIED_BIT_KHR,
                             VK_COMPOSITE_ALPHA_POST_MULTIPLIED_BIT_KHR, VK_COMPOSITE_ALPHA_INHERIT_BIT_KHR}) {
        if ((flags & abi_u32(alpha)) != 0)
            return alpha;
    }
    gpu::refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_WINDOW_SURFACE_PROFILE,
                "The swapchain needs a supported composite alpha mode");
}

VkExtent2D choose_extent(const VkSurfaceCapabilitiesKHR& surface, gpu::drawable_pixels pixels) {
    const auto current = surface.currentExtent;
    if (current.width != std::numeric_limits<uint32_t>::max())
        return current;
    return {std::clamp(pixels.width, surface.minImageExtent.width, surface.maxImageExtent.width),
            std::clamp(pixels.height, surface.minImageExtent.height, surface.maxImageExtent.height)};
}

VkSemaphore binary_semaphore(const device& owner) {
    const auto info_data = info<VkSemaphoreCreateInfo>(VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO);
    VkSemaphore semaphore{};
    create_handle(semaphore,
                  [&](auto* out) { return owner.api.vkCreateSemaphore(owner.handle, &info_data, nullptr, out); },
                  {"vkCreateSemaphore", "Could not create a swapchain semaphore"});
    return semaphore;
}

} // namespace

void swapchain_generation::open(const VolkInstanceTable& instance_api, VkSurfaceKHR surface,
                                const window_options& options, std::optional<uint32_t> stable_format,
                                swapchain_generation* old) {
    const auto& api = owner_.api;
    if (instance_api.vkGetPhysicalDeviceSurfaceCapabilitiesKHR == nullptr || api.vkCreateSwapchainKHR == nullptr ||
        api.vkDestroySwapchainKHR == nullptr || api.vkGetSwapchainImagesKHR == nullptr ||
        api.vkAcquireNextImageKHR == nullptr || api.vkQueuePresentKHR == nullptr || api.vkCreateFence == nullptr ||
        api.vkDestroyFence == nullptr || api.vkResetFences == nullptr || api.vkWaitForFences == nullptr ||
        api.vkQueueWaitIdle == nullptr)
        gpu::refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_WINDOW_SURFACE_PROFILE,
                    "The Vulkan device lacks swapchain commands");

    const auto adapter = owner_.physical.handle;
    VkSurfaceCapabilitiesKHR caps{0, 0, {}, {}, {}, 0, 0, VK_SURFACE_TRANSFORM_IDENTITY_BIT_KHR, 0, 0};
    check(instance_api.vkGetPhysicalDeviceSurfaceCapabilitiesKHR(adapter, surface, &caps),
          {"vkGetPhysicalDeviceSurfaceCapabilitiesKHR", "Could not query the swapchain capabilities"});
    constexpr VkImageUsageFlags capture = VK_IMAGE_USAGE_TRANSFER_SRC_BIT;
    capture_supported = (caps.supportedUsageFlags & capture) != 0;
    extent = choose_extent(caps, options.pixels);
    const bool drawable = options.pixels.available && extent.width != 0 && extent.height != 0;
    if (!drawable && stable_format) {
        format = *stable_format;
        return;
    }
    std::vector<VkSurfaceFormatKHR> formats;
    check(enumerate(formats,
                    [&](auto* count, auto* values) {
                        return instance_api.vkGetPhysicalDeviceSurfaceFormatsKHR(adapter, surface, count, values);
                    }),
          {"vkGetPhysicalDeviceSurfaceFormatsKHR", "Could not query swapchain formats"});
    const auto selected = choose_format(formats, stable_format);
    format = selected.engine;
    if (!drawable)
        return;

    std::vector<VkPresentModeKHR> modes;
    check(enumerate(modes,
                    [&](auto* count, auto* values) {
                        return instance_api.vkGetPhysicalDeviceSurfacePresentModesKHR(adapter, surface, count, values);
                    }),
          {"vkGetPhysicalDeviceSurfacePresentModesKHR", "Could not query swapchain present modes"});
    constexpr VkImageUsageFlags required = VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT | VK_IMAGE_USAGE_TRANSFER_DST_BIT;
    if ((caps.supportedUsageFlags & required) != required)
        gpu::refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_WINDOW_SURFACE_PROFILE,
                    "The surface lacks the required image usage or a usable extent");

    capture_enabled = options.capture && *capture_supported;
    const auto& admission = owner_.physical.presentation;
    if (!admission)
        gpu::refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_WINDOW_SURFACE_PROFILE,
                    "The device has no admitted presentation queue");
    const auto& queues = *admission;
    const std::array families{queues.graphics_family, queues.present_family};
    const bool split = families[0] != families[1];
    const auto extra = caps.minImageCount + uint32_t{caps.minImageCount != std::numeric_limits<uint32_t>::max()};
    const VkSwapchainCreateInfoKHR desc{
        .sType = VK_STRUCTURE_TYPE_SWAPCHAIN_CREATE_INFO_KHR,
        .pNext = nullptr,
        .flags = 0,
        .surface = surface,
        .minImageCount = caps.maxImageCount != 0 ? std::min(extra, caps.maxImageCount) : extra,
        .imageFormat = selected.surface.format,
        .imageColorSpace = selected.surface.colorSpace,
        .imageExtent = extent,
        .imageArrayLayers = 1,
        .imageUsage = required | (capture_enabled ? capture : VkImageUsageFlags{}),
        .imageSharingMode = split ? VK_SHARING_MODE_CONCURRENT : VK_SHARING_MODE_EXCLUSIVE,
        .queueFamilyIndexCount = split ? static_cast<uint32_t>(families.size()) : 0u,
        .pQueueFamilyIndices = split ? families.data() : nullptr,
        .preTransform = caps.currentTransform,
        .compositeAlpha = choose_alpha(caps.supportedCompositeAlpha),
        .presentMode = choose_mode(modes, options.vsync),
        .clipped = capture_enabled ? VK_FALSE : VK_TRUE,
        .oldSwapchain = old != nullptr ? old->handle : VK_NULL_HANDLE,
    };
    // Passing oldSwapchain retires it even when creation fails.
    if (old != nullptr)
        old->driver_retired = true;
    create_handle(handle, [&](auto* out) { return api.vkCreateSwapchainKHR(owner_.handle, &desc, nullptr, out); },
                  {"vkCreateSwapchainKHR", "Could not create the swapchain"});

    present_mode = desc.presentMode;
    supported_modes = std::move(modes);

    std::vector<VkImage> borrowed;
    check(enumerate(borrowed,
                    [&](auto* count, auto* values) {
                        return api.vkGetSwapchainImagesKHR(owner_.handle, handle, count, values);
                    }),
          {"vkGetSwapchainImagesKHR", "Could not enumerate swapchain images"});
    if (borrowed.empty())
        gpu::refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_WINDOW_SURFACE_PROFILE,
                    "The swapchain returned no images");
    images.resize(borrowed.size());
    const auto fence_desc = info<VkFenceCreateInfo>(VK_STRUCTURE_TYPE_FENCE_CREATE_INFO);
    for (size_t i = 0; i < images.size(); ++i) {
        auto& image = images[i];
        image.image = borrowed[i];
        auto view = info<VkImageViewCreateInfo>(VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO);
        view.image = image.image;
        view.viewType = VK_IMAGE_VIEW_TYPE_2D;
        view.format = desc.imageFormat;
        view.subresourceRange = swapchain_color_range;
        create_handle(image.view, [&](auto* out) { return api.vkCreateImageView(owner_.handle, &view, nullptr, out); },
                      {"vkCreateImageView", "Could not create a swapchain image view"});
        image.rendered = binary_semaphore(owner_);
        if (owner_.has_present_fences())
            create_handle(image.presented,
                          [&](auto* out) { return api.vkCreateFence(owner_.handle, &fence_desc, nullptr, out); },
                          {"vkCreateFence", "Could not create a matching present fence"});
        image.initializer = std::make_shared<recording>(owner_);
        image.initializer->initialize_presentation_image(image.image);
    }
    acquires.resize(images.size() + 1);
    for (auto& slot : acquires)
        slot.semaphore = binary_semaphore(owner_);
}

VkResult swapchain_generation::complete_presents(uint64_t timeout) {
    if (!owner_.has_present_fences()) {
        if (std::ranges::none_of(images, &swapchain_image::present_pending))
            return VK_SUCCESS;
        const auto result = owner_.wait_for_present_queue();
        if (result == VK_SUCCESS) {
            for (auto& image : images)
                image.present_pending = false;
        }
        return result;
    }
    for (auto& image : images) {
        if (!image.present_pending)
            continue;
        const auto result = owner_.api.vkWaitForFences(owner_.handle, 1, &image.presented, VK_TRUE, timeout);
        if (result != VK_SUCCESS)
            return result;
        image.present_pending = false;
    }
    return VK_SUCCESS;
}

swapchain_generation::~swapchain_generation() {
    const auto& api = owner_.api;
    for (const auto& slot : acquires) {
        if (slot.semaphore != VK_NULL_HANDLE)
            api.vkDestroySemaphore(owner_.handle, slot.semaphore, nullptr);
    }
    for (auto& image : images) {
        image.initializer.reset();
        if (image.presented != VK_NULL_HANDLE)
            api.vkDestroyFence(owner_.handle, image.presented, nullptr);
        if (image.rendered != VK_NULL_HANDLE)
            api.vkDestroySemaphore(owner_.handle, image.rendered, nullptr);
        if (image.view != VK_NULL_HANDLE)
            api.vkDestroyImageView(owner_.handle, image.view, nullptr);
    }
    if (handle != VK_NULL_HANDLE)
        api.vkDestroySwapchainKHR(owner_.handle, handle, nullptr);
}

} // namespace khaoz::vulkan
