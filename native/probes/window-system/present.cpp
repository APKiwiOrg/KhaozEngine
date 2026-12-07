#include "probe.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <iostream>
#include <limits>

namespace {

constexpr uint64_t timeout_ns = 10'000'000'000;

struct resources {
    VkDevice device{};
    VkSwapchainKHR swapchain{};
    VkCommandPool pool{};
    VkSemaphore acquired{};
    VkSemaphore rendered{};
    VkFence graphics_done{};
    VkFence present_done{};
    bool pending{};

    ~resources() {
        if (device == VK_NULL_HANDLE)
            return;
        if (pending)
            vkDeviceWaitIdle(device);
        vkDestroyFence(device, present_done, nullptr);
        vkDestroyFence(device, graphics_done, nullptr);
        vkDestroySemaphore(device, rendered, nullptr);
        vkDestroySemaphore(device, acquired, nullptr);
        vkDestroyCommandPool(device, pool, nullptr);
        vkDestroySwapchainKHR(device, swapchain, nullptr);
        vkDestroyDevice(device, nullptr);
    }
};

struct selected_completion {
    const char* fence_extension{};
    bool wait{};
};

selected_completion open_device(resources& state, device_profile profile, completion_options available) {
    const auto properties = enumerate<VkExtensionProperties>(
        [&](uint32_t* count, VkExtensionProperties* values) {
            return vkEnumerateDeviceExtensionProperties(profile.adapter, nullptr, count, values);
        },
        "vkEnumerateDeviceExtensionProperties");
    require(has_extension(properties, VK_KHR_SWAPCHAIN_EXTENSION_NAME), "VK_KHR_swapchain is unavailable");
    const char* fence_extension{};
    if (available.khr_surface_maintenance && has_extension(properties, VK_KHR_SWAPCHAIN_MAINTENANCE_1_EXTENSION_NAME))
        fence_extension = VK_KHR_SWAPCHAIN_MAINTENANCE_1_EXTENSION_NAME;
    else if (available.ext_surface_maintenance &&
             has_extension(properties, VK_EXT_SWAPCHAIN_MAINTENANCE_1_EXTENSION_NAME))
        fence_extension = VK_EXT_SWAPCHAIN_MAINTENANCE_1_EXTENSION_NAME;
    const bool present_wait = has_extension(properties, VK_KHR_PRESENT_WAIT_EXTENSION_NAME) &&
                              has_extension(properties, VK_KHR_PRESENT_ID_EXTENSION_NAME);

    auto maintenance = vk_record<VkPhysicalDeviceSwapchainMaintenance1FeaturesKHR>(
        VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_SWAPCHAIN_MAINTENANCE_1_FEATURES_KHR);
    auto id =
        vk_record<VkPhysicalDevicePresentIdFeaturesKHR>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PRESENT_ID_FEATURES_KHR);
    auto wait =
        vk_record<VkPhysicalDevicePresentWaitFeaturesKHR>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PRESENT_WAIT_FEATURES_KHR);
    auto features = vk_record<VkPhysicalDeviceFeatures2>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_FEATURES_2);
    if (present_wait) {
        id.pNext = &wait;
        features.pNext = &id;
    }
    if (fence_extension != nullptr) {
        maintenance.pNext = features.pNext;
        features.pNext = &maintenance;
    }
    vkGetPhysicalDeviceFeatures2(profile.adapter, &features);

    selected_completion selected{};
    const void* device_features{};
    std::vector<const char*> extensions{VK_KHR_SWAPCHAIN_EXTENSION_NAME};
    if (maintenance.swapchainMaintenance1) {
        selected.fence_extension = fence_extension;
        extensions.push_back(fence_extension);
        maintenance.pNext = nullptr;
        device_features = &maintenance;
    } else if (id.presentId && wait.presentWait) {
        selected.wait = true;
        extensions.push_back(VK_KHR_PRESENT_ID_EXTENSION_NAME);
        extensions.push_back(VK_KHR_PRESENT_WAIT_EXTENSION_NAME);
        device_features = &id;
    }

    constexpr float priority = 1;
    std::array<VkDeviceQueueCreateInfo, 2> queues{};
    for (auto& queue : queues) {
        queue.sType = VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO;
        queue.queueCount = 1;
        queue.pQueuePriorities = &priority;
    }
    queues[0].queueFamilyIndex = profile.graphics_family;
    queues[1].queueFamilyIndex = profile.present_family;
    auto create = vk_record<VkDeviceCreateInfo>(VK_STRUCTURE_TYPE_DEVICE_CREATE_INFO);
    create.pNext = device_features;
    create.queueCreateInfoCount = profile.graphics_family == profile.present_family ? 1u : 2u;
    create.pQueueCreateInfos = queues.data();
    create.enabledExtensionCount = static_cast<uint32_t>(extensions.size());
    create.ppEnabledExtensionNames = extensions.data();
    check(vkCreateDevice(profile.adapter, &create, nullptr, &state.device), "vkCreateDevice");
    return selected;
}

VkExtent2D extent(const window& wnd, const VkSurfaceCapabilitiesKHR& capabilities) {
    if (capabilities.currentExtent.width != std::numeric_limits<uint32_t>::max())
        return capabilities.currentExtent;
    int width{}, height{};
    require(SDL_GetWindowSizeInPixels(wnd.handle, &width, &height), SDL_GetError());
    require(width > 0 && height > 0, "Window has no drawable extent");
    return {
        std::clamp(static_cast<uint32_t>(width), capabilities.minImageExtent.width, capabilities.maxImageExtent.width),
        std::clamp(static_cast<uint32_t>(height), capabilities.minImageExtent.height,
                   capabilities.maxImageExtent.height)};
}

void open_swapchain(resources& state, const window& wnd, VkSurfaceKHR surface, device_profile profile) {
    VkSurfaceCapabilitiesKHR capabilities{};
    check(vkGetPhysicalDeviceSurfaceCapabilitiesKHR(profile.adapter, surface, &capabilities),
          "vkGetPhysicalDeviceSurfaceCapabilitiesKHR");
    constexpr auto required_usage = VK_IMAGE_USAGE_TRANSFER_DST_BIT | VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT;
    require((capabilities.supportedUsageFlags & required_usage) == required_usage,
            "Surface lacks the required image usage");
    const auto formats = enumerate<VkSurfaceFormatKHR>(
        [&](uint32_t* count, VkSurfaceFormatKHR* values) {
            return vkGetPhysicalDeviceSurfaceFormatsKHR(profile.adapter, surface, count, values);
        },
        "vkGetPhysicalDeviceSurfaceFormatsKHR");
    const auto formats_match = std::ranges::find_if(formats, [](const auto& entry) {
        return entry.format == VK_FORMAT_B8G8R8A8_UNORM && entry.colorSpace == VK_COLOR_SPACE_SRGB_NONLINEAR_KHR;
    });
    require(!formats.empty(), "Surface has no formats");
    const auto format = formats_match == formats.end() ? formats.front() : *formats_match;
    constexpr auto alpha_modes =
        std::array{VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR, VK_COMPOSITE_ALPHA_PRE_MULTIPLIED_BIT_KHR,
                   VK_COMPOSITE_ALPHA_POST_MULTIPLIED_BIT_KHR, VK_COMPOSITE_ALPHA_INHERIT_BIT_KHR};
    const auto alpha = std::ranges::find_if(
        alpha_modes, [&](auto mode) { return (capabilities.supportedCompositeAlpha & mode) != 0; });
    require(alpha != alpha_modes.end(), "Surface has no usable composite alpha mode");
    const auto pixels = extent(wnd, capabilities);
    require(pixels.width > 0 && pixels.height > 0, "Surface reports zero extent");
    const std::array families{profile.graphics_family, profile.present_family};
    auto info = vk_record<VkSwapchainCreateInfoKHR>(VK_STRUCTURE_TYPE_SWAPCHAIN_CREATE_INFO_KHR);
    info.surface = surface;
    info.minImageCount = capabilities.minImageCount;
    if (capabilities.maxImageCount == 0 || info.minImageCount < capabilities.maxImageCount)
        ++info.minImageCount;
    info.imageFormat = format.format == VK_FORMAT_UNDEFINED ? VK_FORMAT_B8G8R8A8_UNORM : format.format;
    info.imageColorSpace = format.colorSpace;
    info.imageExtent = pixels;
    info.imageArrayLayers = 1;
    info.imageUsage = required_usage;
    info.imageSharingMode = VK_SHARING_MODE_EXCLUSIVE;
    if (families[0] != families[1]) {
        info.imageSharingMode = VK_SHARING_MODE_CONCURRENT;
        info.queueFamilyIndexCount = static_cast<uint32_t>(families.size());
        info.pQueueFamilyIndices = families.data();
    }
    info.preTransform = capabilities.currentTransform;
    info.compositeAlpha = *alpha;
    info.presentMode = VK_PRESENT_MODE_FIFO_KHR;
    info.clipped = VK_TRUE;
    check(vkCreateSwapchainKHR(state.device, &info, nullptr, &state.swapchain), "vkCreateSwapchainKHR");
    std::cout << "swapchain-extent=" << pixels.width << 'x' << pixels.height << " format=" << info.imageFormat
              << std::endl;
}

VkCommandBuffer make_commands(resources& state, uint32_t family) {
    auto pool = vk_record<VkCommandPoolCreateInfo>(VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO);
    pool.queueFamilyIndex = family;
    check(vkCreateCommandPool(state.device, &pool, nullptr, &state.pool), "vkCreateCommandPool");
    auto allocation = vk_record<VkCommandBufferAllocateInfo>(VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO);
    allocation.commandPool = state.pool;
    allocation.level = VK_COMMAND_BUFFER_LEVEL_PRIMARY;
    allocation.commandBufferCount = 1;
    VkCommandBuffer command{};
    check(vkAllocateCommandBuffers(state.device, &allocation, &command), "vkAllocateCommandBuffers");
    return command;
}

void clear(VkCommandBuffer commands, VkImage image) {
    auto begin = vk_record<VkCommandBufferBeginInfo>(VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO);
    begin.flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT;
    check(vkBeginCommandBuffer(commands, &begin), "vkBeginCommandBuffer");
    auto barrier = vk_record<VkImageMemoryBarrier>(VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER);
    barrier.dstAccessMask = VK_ACCESS_TRANSFER_WRITE_BIT;
    barrier.oldLayout = VK_IMAGE_LAYOUT_UNDEFINED;
    barrier.newLayout = VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL;
    barrier.srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
    barrier.dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
    barrier.image = image;
    barrier.subresourceRange = {VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1};
    vkCmdPipelineBarrier(commands, VK_PIPELINE_STAGE_TRANSFER_BIT, VK_PIPELINE_STAGE_TRANSFER_BIT, 0, 0, nullptr, 0,
                         nullptr, 1, &barrier);
    constexpr VkClearColorValue color{{0.25f, 0.5f, 0.75f, 1.0f}};
    vkCmdClearColorImage(commands, image, barrier.newLayout, &color, 1, &barrier.subresourceRange);
    barrier.srcAccessMask = VK_ACCESS_TRANSFER_WRITE_BIT;
    barrier.dstAccessMask = 0;
    barrier.oldLayout = VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL;
    barrier.newLayout = VK_IMAGE_LAYOUT_PRESENT_SRC_KHR;
    vkCmdPipelineBarrier(commands, VK_PIPELINE_STAGE_TRANSFER_BIT, VK_PIPELINE_STAGE_BOTTOM_OF_PIPE_BIT, 0, 0, nullptr,
                         0, nullptr, 1, &barrier);
    check(vkEndCommandBuffer(commands), "vkEndCommandBuffer");
}

void submit_frame(resources& state, VkQueue queue, VkCommandBuffer command) {
    constexpr VkPipelineStageFlags stage = VK_PIPELINE_STAGE_TRANSFER_BIT;
    auto submit = vk_record<VkSubmitInfo>(VK_STRUCTURE_TYPE_SUBMIT_INFO);
    submit.waitSemaphoreCount = 1;
    submit.pWaitSemaphores = &state.acquired;
    submit.pWaitDstStageMask = &stage;
    submit.commandBufferCount = 1;
    submit.pCommandBuffers = &command;
    submit.signalSemaphoreCount = 1;
    submit.pSignalSemaphores = &state.rendered;
    check(vkQueueSubmit(queue, 1, &submit, state.graphics_done), "vkQueueSubmit");
}

bool complete_present(resources& state, VkQueue queue, uint32_t image, selected_completion completion) {
    constexpr uint64_t present_id = 1;
    auto id = vk_record<VkPresentIdKHR>(VK_STRUCTURE_TYPE_PRESENT_ID_KHR);
    id.swapchainCount = 1;
    id.pPresentIds = &present_id;
    auto fence = vk_record<VkSwapchainPresentFenceInfoKHR>(VK_STRUCTURE_TYPE_SWAPCHAIN_PRESENT_FENCE_INFO_KHR);
    fence.swapchainCount = 1;
    fence.pFences = &state.present_done;
    auto info = vk_record<VkPresentInfoKHR>(VK_STRUCTURE_TYPE_PRESENT_INFO_KHR);
    if (completion.fence_extension != nullptr)
        info.pNext = &fence;
    else if (completion.wait)
        info.pNext = &id;
    info.waitSemaphoreCount = 1;
    info.pWaitSemaphores = &state.rendered;
    info.swapchainCount = 1;
    info.pSwapchains = &state.swapchain;
    info.pImageIndices = &image;
    const VkResult result = vkQueuePresentKHR(queue, &info);
    std::cout << "present-result=" << result << std::endl;
    if (result != VK_SUBOPTIMAL_KHR)
        check(result, "vkQueuePresentKHR");
    SDL_PumpEvents();
    check(vkWaitForFences(state.device, 1, &state.graphics_done, VK_TRUE, timeout_ns), "graphics fence");
    std::cout << "graphics-complete=1" << std::endl;
    if (completion.fence_extension != nullptr) {
        check(vkWaitForFences(state.device, 1, &state.present_done, VK_TRUE, timeout_ns), "present ownership fence");
        std::cout << "present-completion=" << completion.fence_extension << std::endl;
    } else if (completion.wait) {
        const auto wait =
            std::bit_cast<PFN_vkWaitForPresentKHR>(vkGetDeviceProcAddr(state.device, "vkWaitForPresentKHR"));
        require(wait != nullptr, "vkWaitForPresentKHR was not exported");
        check(wait(state.device, state.swapchain, present_id, timeout_ns), "vkWaitForPresentKHR");
        std::cout << "present-completion=" << VK_KHR_PRESENT_WAIT_EXTENSION_NAME << std::endl;
    } else {
        std::cout << "present-completion=unavailable" << std::endl;
        return false;
    }
    state.pending = false;
    return true;
}

} // namespace

bool present_frame(const window& wnd, VkSurfaceKHR surface, device_profile profile, completion_options available) {
    resources state;
    const auto completion = open_device(state, profile, available);
    open_swapchain(state, wnd, surface, profile);
    const auto images = enumerate<VkImage>(
        [&](uint32_t* count, VkImage* values) {
            return vkGetSwapchainImagesKHR(state.device, state.swapchain, count, values);
        },
        "vkGetSwapchainImagesKHR");
    const auto commands = make_commands(state, profile.graphics_family);
    const auto semaphore = vk_record<VkSemaphoreCreateInfo>(VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO);
    const auto fence = vk_record<VkFenceCreateInfo>(VK_STRUCTURE_TYPE_FENCE_CREATE_INFO);
    check(vkCreateSemaphore(state.device, &semaphore, nullptr, &state.acquired), "acquire semaphore");
    check(vkCreateSemaphore(state.device, &semaphore, nullptr, &state.rendered), "render semaphore");
    check(vkCreateFence(state.device, &fence, nullptr, &state.graphics_done), "graphics fence creation");
    if (completion.fence_extension != nullptr)
        check(vkCreateFence(state.device, &fence, nullptr, &state.present_done), "present fence creation");
    uint32_t image{};
    const VkResult result =
        vkAcquireNextImageKHR(state.device, state.swapchain, timeout_ns, state.acquired, nullptr, &image);
    std::cout << "acquire-result=" << result << " image=" << image << std::endl;
    if (result != VK_SUBOPTIMAL_KHR)
        check(result, "vkAcquireNextImageKHR");
    state.pending = true;
    clear(commands, images.at(image));
    VkQueue graphics{}, present{};
    vkGetDeviceQueue(state.device, profile.graphics_family, 0, &graphics);
    vkGetDeviceQueue(state.device, profile.present_family, 0, &present);
    submit_frame(state, graphics, commands);
    SDL_PumpEvents();
    return complete_present(state, present, image, completion);
}
