#pragma once

#include "gpu_window_driver.hpp"

#include <utility>

namespace khaoz::gpu::test {

struct frame_commands {
    VkImage initialized{};
    VkImage transitioned{};
    VkImageView view{};
    VkImageLayout final_layout{};
    bool cleared{};
};

struct frame_driver {
    static constexpr uint32_t image_count = 2;

    window_driver admission;
    std::vector<uint32_t> acquired;
    std::vector<uint32_t> presented;
    std::vector<VkImageView> written;
    std::vector<VkImageView> destroyed_views;
    std::vector<uint64_t> acquire_timeouts;
    std::vector<uint32_t> sharing_families;
    std::unordered_map<VkCommandBuffer, frame_commands> recordings;
    struct observed_policy {
        VkSharingMode sharing{};
        VkCompositeAlphaFlagBitsKHR alpha{VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR};
        uint32_t image_count{};
        VkImageUsageFlags usage{};
    } swapchain;
    VkSurfaceCapabilitiesKHR caps{2,
                                  2,
                                  {640, 480},
                                  {4, 4},
                                  {2048, 2048},
                                  1,
                                  VK_SURFACE_TRANSFORM_IDENTITY_BIT_KHR,
                                  VK_SURFACE_TRANSFORM_IDENTITY_BIT_KHR,
                                  VK_COMPOSITE_ALPHA_PRE_MULTIPLIED_BIT_KHR,
                                  abi_u32(VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT) |
                                      abi_u32(VK_IMAGE_USAGE_TRANSFER_DST_BIT) |
                                      abi_u32(VK_IMAGE_USAGE_TRANSFER_SRC_BIT)};
    VkQueue submitted_queue{};
    VkQueue presented_queue{};
    VkSemaphore acquire_signal{};
    VkSemaphore present_signal{};
    std::array<VkSemaphore, image_count> pending_present_waits{};
    std::unordered_map<VkSemaphore, uint64_t> pending_acquire_waits;
    uint64_t submitted{};
    uint64_t completed{};
    uint64_t final_writer{};
    uint64_t present_wait{};
    uint64_t acquire_waits{};
    unsigned destroyed_chains{};
    uintptr_t semaphore_token{400};
    uintptr_t pool_token{500};
    bool complete_on_submit{true};
    bool acquire_timeout{};
    bool poll_before_ready{};
    bool fail_writer{};
    void (*on_acquire)(){};
    void (*on_present)(){};
    void (*on_timeline_wait)(uint64_t){};
    static inline thread_local frame_driver* active{};

    frame_driver() {
        // Teardown can run while the startup fixture refuses host allocations.
        destroyed_views.reserve(image_count);
        active = this;
        admission.pixels = {320, 240, true, 0};
        admission.presentation_proc = device_proc;
        admission.presentation_instance_proc = instance_proc;
    }

    ~frame_driver() { active = nullptr; }
    frame_driver(const frame_driver&) = delete;
    frame_driver& operator=(const frame_driver&) = delete;

    static VkImage image(uint32_t index) { return window_token<VkImage>(200u + index); }
    static VkImageView view(uint32_t index) { return window_token<VkImageView>(300u + index); }
    static VkSemaphore timeline() { return window_token<VkSemaphore>(5); }

    static VKAPI_ATTR VkResult VKAPI_CALL capabilities(VkPhysicalDevice, VkSurfaceKHR, VkSurfaceCapabilitiesKHR* out) {
        *out = active->caps;
        return VK_SUCCESS;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL create_swapchain(VkDevice, const VkSwapchainCreateInfoKHR* desc,
                                                           const VkAllocationCallbacks*, VkSwapchainKHR* out) {
        active->swapchain = {desc->imageSharingMode, desc->compositeAlpha, desc->minImageCount, desc->imageUsage};
        if (desc->queueFamilyIndexCount != 0)
            active->sharing_families.assign(desc->pQueueFamilyIndices,
                                            desc->pQueueFamilyIndices + desc->queueFamilyIndexCount);
        *out = window_token<VkSwapchainKHR>(100);
        return VK_SUCCESS;
    }

    static VKAPI_ATTR void VKAPI_CALL destroy_swapchain(VkDevice, VkSwapchainKHR, const VkAllocationCallbacks*) {
        ++active->destroyed_chains;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL images(VkDevice, VkSwapchainKHR, uint32_t* count, VkImage* out) {
        *count = image_count;
        if (out != nullptr) {
            for (uint32_t index = 0; index < image_count; ++index)
                out[index] = image(index);
        }
        return VK_SUCCESS;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL create_view(VkDevice, const VkImageViewCreateInfo* desc,
                                                      const VkAllocationCallbacks*, VkImageView* out) {
        *out = desc->image == image(0) ? view(0) : view(1);
        return VK_SUCCESS;
    }

    static VKAPI_ATTR void VKAPI_CALL destroy_view(VkDevice, VkImageView handle, const VkAllocationCallbacks*) {
        active->destroyed_views.push_back(handle);
    }

    static VKAPI_ATTR VkResult VKAPI_CALL create_semaphore(VkDevice dev, const VkSemaphoreCreateInfo* desc,
                                                           const VkAllocationCallbacks* alloc, VkSemaphore* out) {
        if (desc->pNext != nullptr)
            return window_driver::create_timeline(dev, desc, alloc, out);
        *out = window_token<VkSemaphore>(++active->semaphore_token);
        return VK_SUCCESS;
    }

    static VKAPI_ATTR void VKAPI_CALL destroy_semaphore(VkDevice dev, VkSemaphore handle,
                                                        const VkAllocationCallbacks* alloc) {
        if (handle == timeline())
            window_driver::destroy_timeline(dev, handle, alloc);
    }

    static VKAPI_ATTR VkResult VKAPI_CALL create_pool(VkDevice, const VkCommandPoolCreateInfo*,
                                                      const VkAllocationCallbacks*, VkCommandPool* out) {
        *out = window_token<VkCommandPool>(++active->pool_token);
        return VK_SUCCESS;
    }

    static VKAPI_ATTR void VKAPI_CALL destroy_pool(VkDevice, VkCommandPool, const VkAllocationCallbacks*) {}

    static VKAPI_ATTR VkResult VKAPI_CALL allocate_commands(VkDevice, const VkCommandBufferAllocateInfo*,
                                                            VkCommandBuffer* out) {
        *out = window_token<VkCommandBuffer>(++active->pool_token);
        active->recordings.try_emplace(*out);
        return VK_SUCCESS;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL begin(VkCommandBuffer, const VkCommandBufferBeginInfo*) { return VK_SUCCESS; }
    static VKAPI_ATTR VkResult VKAPI_CALL end(VkCommandBuffer) { return VK_SUCCESS; }

    static VKAPI_ATTR void VKAPI_CALL barrier(VkCommandBuffer list, const VkDependencyInfo* deps) {
        auto& commands = active->recordings.at(list);
        for (const auto& change : std::span{deps->pImageMemoryBarriers, deps->imageMemoryBarrierCount}) {
            if (change.oldLayout == VK_IMAGE_LAYOUT_UNDEFINED)
                commands.initialized = change.image;
            if (change.newLayout == VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL)
                commands.transitioned = change.image;
            commands.final_layout = change.newLayout;
        }
    }

    static VKAPI_ATTR void VKAPI_CALL begin_rendering(VkCommandBuffer list, const VkRenderingInfo* rendering) {
        auto& commands = active->recordings.at(list);
        if (rendering->colorAttachmentCount != 1)
            return;
        commands.view = rendering->pColorAttachments[0].imageView;
        commands.cleared = rendering->pColorAttachments[0].loadOp == VK_ATTACHMENT_LOAD_OP_CLEAR;
    }

    static VKAPI_ATTR void VKAPI_CALL end_rendering(VkCommandBuffer) {}

    static VKAPI_ATTR VkResult VKAPI_CALL create_sampler(VkDevice, const VkSamplerCreateInfo*,
                                                         const VkAllocationCallbacks*, VkSampler* out) {
        *out = window_token<VkSampler>(600);
        return VK_SUCCESS;
    }

    static VKAPI_ATTR void VKAPI_CALL destroy_sampler(VkDevice, VkSampler, const VkAllocationCallbacks*) {}

    static VKAPI_ATTR VkResult VKAPI_CALL acquire(VkDevice, VkSwapchainKHR, uint64_t timeout, VkSemaphore signal,
                                                  VkFence, uint32_t* index) {
        auto& self = *active;
        if (self.on_acquire != nullptr)
            self.on_acquire();
        self.acquire_timeouts.push_back(timeout);
        if (self.acquire_timeout)
            return timeout == 0 ? VK_NOT_READY : VK_TIMEOUT;
        if (self.poll_before_ready && timeout == 0)
            return VK_NOT_READY;
        const auto pending = self.pending_acquire_waits.find(signal);
        if (self.final_writer != 0 || self.acquire_signal != VK_NULL_HANDLE ||
            (pending != self.pending_acquire_waits.end() && pending->second > self.completed))
            return VK_ERROR_INITIALIZATION_FAILED;
        *index = static_cast<uint32_t>(self.acquired.size() % image_count);
        self.acquired.push_back(*index);
        self.acquire_signal = signal;
        return VK_SUCCESS;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL completion(VkDevice, VkSemaphore, uint64_t* value) {
        *value = active->completed;
        return VK_SUCCESS;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL wait_for_completion(VkDevice, const VkSemaphoreWaitInfo* wait, uint64_t) {
        auto& self = *active;
        if (wait->semaphoreCount != 1 || wait->pSemaphores[0] != timeline() || wait->pValues[0] > self.submitted)
            return VK_ERROR_INITIALIZATION_FAILED;
        const auto required = wait->pValues[0];
        if (self.completed < required && self.on_timeline_wait != nullptr)
            self.on_timeline_wait(required);
        return self.completed >= required ? VK_SUCCESS : VK_TIMEOUT;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL submit(VkQueue queue, uint32_t count, const VkSubmitInfo2* info_data,
                                                 VkFence) {
        auto& self = *active;
        if (count != 1)
            return VK_ERROR_INITIALIZATION_FAILED;
        self.submitted_queue = queue;
        VkSemaphore waited{};
        uint64_t wait_value{};
        if (info_data->waitSemaphoreInfoCount == 1) {
            waited = info_data->pWaitSemaphoreInfos[0].semaphore;
            wait_value = info_data->pWaitSemaphoreInfos[0].value;
        }
        VkSemaphore signaled{};
        uint64_t signal_value{};
        if (info_data->signalSemaphoreInfoCount == 1) {
            signaled = info_data->pSignalSemaphoreInfos[0].semaphore;
            signal_value = info_data->pSignalSemaphoreInfos[0].value;
        }
        if (info_data->commandBufferInfoCount == 0) {
            if (signaled != VK_NULL_HANDLE) {
                if (waited != timeline() || wait_value == 0 || wait_value != self.final_writer ||
                    std::ranges::find(self.pending_present_waits, signaled) != self.pending_present_waits.end())
                    return VK_ERROR_INITIALIZATION_FAILED;
                self.present_wait = wait_value;
                self.present_signal = signaled;
            } else if (!self.consume(waited)) {
                return VK_ERROR_INITIALIZATION_FAILED;
            }
            return VK_SUCCESS;
        }
        const auto command_lists = std::span{info_data->pCommandBufferInfos, info_data->commandBufferInfoCount};
        const auto& render = self.recordings.at(command_lists.back().commandBuffer);
        const bool window_write = render.view != VK_NULL_HANDLE;
        if (signaled != timeline() || (window_write && self.acquired.empty()))
            return VK_ERROR_INITIALIZATION_FAILED;
        if (window_write) {
            const auto index = self.acquired.back();
            if (render.view != view(index) || render.transitioned != image(index) || !render.cleared ||
                render.final_layout != VK_IMAGE_LAYOUT_PRESENT_SRC_KHR)
                return VK_ERROR_INITIALIZATION_FAILED;
            if (self.fail_writer)
                return VK_ERROR_OUT_OF_HOST_MEMORY;
            const bool first_use = std::ranges::find(self.written, render.view) == self.written.end();
            if ((command_lists.size() == 2) != first_use ||
                (first_use && self.recordings.at(command_lists.front().commandBuffer).initialized != image(index)))
                return VK_ERROR_INITIALIZATION_FAILED;
            if (self.final_writer == 0 ? !self.consume(waited) : waited != VK_NULL_HANDLE)
                return VK_ERROR_INITIALIZATION_FAILED;
            if (waited != VK_NULL_HANDLE)
                self.pending_acquire_waits.insert_or_assign(waited, signal_value);
            self.final_writer = signal_value;
            self.written.push_back(render.view);
        } else if (waited != VK_NULL_HANDLE) {
            return VK_ERROR_INITIALIZATION_FAILED;
        }
        self.submitted = signal_value;
        if (self.complete_on_submit)
            self.completed = self.submitted;
        return VK_SUCCESS;
    }

    bool consume(VkSemaphore waited) {
        if (waited == VK_NULL_HANDLE || waited != acquire_signal)
            return false;
        acquire_signal = VK_NULL_HANDLE;
        pending_present_waits[acquired.back()] = VK_NULL_HANDLE;
        ++acquire_waits;
        return true;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL present(VkQueue queue, const VkPresentInfoKHR* desc) {
        auto& self = *active;
        if (self.on_present != nullptr)
            self.on_present();
        if (desc->swapchainCount != 1 || desc->waitSemaphoreCount != 1 ||
            *desc->pWaitSemaphores != self.present_signal || self.present_signal == VK_NULL_HANDLE ||
            *desc->pSwapchains != window_token<VkSwapchainKHR>(100) || *desc->pImageIndices != self.acquired.back())
            return VK_ERROR_INITIALIZATION_FAILED;
        self.presented_queue = queue;
        self.presented.push_back(*desc->pImageIndices);
        self.pending_present_waits[*desc->pImageIndices] = self.present_signal;
        self.final_writer = 0;
        self.present_signal = VK_NULL_HANDLE;
        return VK_SUCCESS;
    }

    static PFN_vkVoidFunction device_proc(std::string_view name) {
        static const std::pair<std::string_view, PFN_vkVoidFunction> commands[]{
            {"vkAcquireNextImageKHR", window_driver::command(acquire)},
            {"vkGetSemaphoreCounterValue", window_driver::command(completion)},
            {"vkWaitSemaphores", window_driver::command(wait_for_completion)},
            {"vkQueueSubmit2", window_driver::command(submit)},
            {"vkQueuePresentKHR", window_driver::command(present)},
            {"vkCreateSwapchainKHR", window_driver::command(create_swapchain)},
            {"vkDestroySwapchainKHR", window_driver::command(destroy_swapchain)},
            {"vkGetSwapchainImagesKHR", window_driver::command(images)},
            {"vkCreateImageView", window_driver::command(create_view)},
            {"vkDestroyImageView", window_driver::command(destroy_view)},
            {"vkCreateSemaphore", window_driver::command(create_semaphore)},
            {"vkDestroySemaphore", window_driver::command(destroy_semaphore)},
            {"vkCreateCommandPool", window_driver::command(create_pool)},
            {"vkDestroyCommandPool", window_driver::command(destroy_pool)},
            {"vkAllocateCommandBuffers", window_driver::command(allocate_commands)},
            {"vkBeginCommandBuffer", window_driver::command(begin)},
            {"vkEndCommandBuffer", window_driver::command(end)},
            {"vkCmdPipelineBarrier2", window_driver::command(barrier)},
            {"vkCmdBeginRendering", window_driver::command(begin_rendering)},
            {"vkCmdEndRendering", window_driver::command(end_rendering)},
            {"vkCreateSampler", window_driver::command(create_sampler)},
            {"vkDestroySampler", window_driver::command(destroy_sampler)},
        };
        const auto found = std::ranges::find(commands, name, &std::pair<std::string_view, PFN_vkVoidFunction>::first);
        return found != std::end(commands) ? found->second : nullptr;
    }

    static PFN_vkVoidFunction instance_proc(std::string_view name) {
        return name == "vkGetPhysicalDeviceSurfaceCapabilitiesKHR" ? window_driver::command(capabilities) : nullptr;
    }
};

} // namespace khaoz::gpu::test
