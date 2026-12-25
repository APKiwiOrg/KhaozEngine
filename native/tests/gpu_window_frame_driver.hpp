#pragma once

#include "gpu_window_driver.hpp"

#include <unordered_set>
#include <utility>

namespace khaoz::gpu::test {

struct frame_commands {
    VkImage initialized{};
    VkImage transitioned{};
    VkImageView view{};
    VkImageLayout final_layout{};
    VkImage copied{};
    VkImage copy_destination{};
    VkClearColorValue clear_color{};
    VkClearColorValue copied_color{};
    bool pass_active{};
    bool cleared{};
};

struct frame_driver {
    static constexpr uint32_t image_count = 2;

    window_driver admission;
    std::vector<uint32_t> acquired;
    std::vector<uint32_t> presented;
    std::vector<VkImageView> written;
    struct capture_receipt {
        VkImage source;
        VkImage destination;
        VkClearColorValue color;
    };
    std::vector<capture_receipt> captured;
    std::vector<VkImageView> destroyed_views;
    std::vector<uint64_t> acquire_timeouts;
    std::vector<uint32_t> sharing_families;
    std::unordered_map<VkCommandBuffer, frame_commands> recordings;
    struct observed_policy {
        VkSharingMode sharing{};
        VkCompositeAlphaFlagBitsKHR alpha{VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR};
        uint32_t image_count{};
        VkImageUsageFlags usage{};
        VkBool32 clipped{};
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
    struct present_receipt {
        VkSwapchainKHR chain{};
        VkSemaphore waiting{};
        bool completed{};
    };
    std::unordered_map<VkFence, present_receipt> present_fences;
    struct unfenced_present {
        VkSwapchainKHR chain{};
        uint32_t image{};
        VkSemaphore waiting{};
        bool reacquired{};
    };
    std::vector<unfenced_present> unfenced_presents;
    std::vector<VkQueue> idle_waits;
    VkResult next_queue_idle{VK_SUCCESS};
    void (*on_queue_idle)(){};
    std::unordered_set<VkSwapchainKHR> live_chains;
    std::unordered_set<VkSwapchainKHR> retired_chains;
    std::vector<VkSwapchainKHR> old_chains;
    VkSwapchainKHR acquired_chain{};
    VkFence held_present{};
    VkFence held_host_completion{};
    VkFence fail_next_fence_poll{};
    VkResult fence_poll_failure{VK_ERROR_OUT_OF_HOST_MEMORY};
    VkSemaphore held_acquire{};
    uintptr_t chain_token{99};
    uintptr_t fence_token{1000};
    bool hold_next_present{};
    bool hold_next_acquire{};
    bool lost{};
    bool unsafe_release{};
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
    VkResult next_acquire_result{VK_SUCCESS};
    VkResult next_present_result{VK_SUCCESS};
    VkResult next_create_result{VK_SUCCESS};
    VkResult next_view_result{VK_SUCCESS};
    VkResult next_fence_wait{VK_SUCCESS};
    void (*on_acquire)(){};
    void (*on_present)(){};
    void (*on_timeline_wait)(uint64_t){};
    static inline thread_local frame_driver* active{};

    frame_driver() {
        // Teardown can run while the startup fixture refuses host allocations.
        destroyed_views.reserve(size_t{image_count} * 4);
        active = this;
        admission.pixels = {320, 240, true, 0};
        admission.presentation_proc = device_proc;
        admission.presentation_instance_proc = instance_proc;
    }

    ~frame_driver() { active = nullptr; }
    frame_driver(const frame_driver&) = delete;
    frame_driver& operator=(const frame_driver&) = delete;

    static VkImage image(uint32_t index, VkSwapchainKHR chain = window_token<VkSwapchainKHR>(100)) {
        return window_token<VkImage>(200u + (std::bit_cast<uintptr_t>(chain) - 100u) * image_count + index);
    }
    static VkImageView view(uint32_t index) { return window_token<VkImageView>(300u + index); }
    static VkImage orphan_image() { return window_token<VkImage>(900); }
    static VkImageView orphan_view() { return window_token<VkImageView>(1000); }
    static VkImageView image_view(VkImage handle) {
        return window_token<VkImageView>(std::bit_cast<uintptr_t>(handle) + 100u);
    }
    static VkSemaphore timeline() { return window_token<VkSemaphore>(5); }

    bool present_reads(VkSwapchainKHR chain) const {
        return std::ranges::any_of(
                   present_fences,
                   [&](const auto& item) { return item.second.chain == chain && !item.second.completed; }) ||
               std::ranges::find(unfenced_presents, chain, &unfenced_present::chain) != unfenced_presents.end();
    }

    bool present_reads(VkSemaphore signal) const {
        return std::ranges::any_of(
                   present_fences,
                   [&](const auto& item) { return item.second.waiting == signal && !item.second.completed; }) ||
               std::ranges::find(unfenced_presents, signal, &unfenced_present::waiting) != unfenced_presents.end();
    }

    bool present_signal_busy(VkSemaphore signal) const {
        return admission.maintenance ? present_reads(signal)
                                     : std::ranges::any_of(unfenced_presents, [&](const auto& item) {
                                           return item.waiting == signal && !item.reacquired;
                                       });
    }

    static VKAPI_ATTR VkResult VKAPI_CALL capabilities(VkPhysicalDevice, VkSurfaceKHR, VkSurfaceCapabilitiesKHR* out) {
        *out = active->caps;
        return VK_SUCCESS;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL create_swapchain(VkDevice, const VkSwapchainCreateInfoKHR* desc,
                                                           const VkAllocationCallbacks*, VkSwapchainKHR* out) {
        active->swapchain = {desc->imageSharingMode, desc->compositeAlpha, desc->minImageCount, desc->imageUsage,
                             desc->clipped};
        if (desc->queueFamilyIndexCount != 0)
            active->sharing_families.assign(desc->pQueueFamilyIndices,
                                            desc->pQueueFamilyIndices + desc->queueFamilyIndexCount);
        active->old_chains.push_back(desc->oldSwapchain);
        if (desc->oldSwapchain != VK_NULL_HANDLE && (!active->live_chains.contains(desc->oldSwapchain) ||
                                                     !active->retired_chains.insert(desc->oldSwapchain).second))
            return VK_ERROR_INITIALIZATION_FAILED;
        const auto result = std::exchange(active->next_create_result, VK_SUCCESS);
        if (result != VK_SUCCESS)
            return result;
        *out = window_token<VkSwapchainKHR>(++active->chain_token);
        active->live_chains.insert(*out);
        return VK_SUCCESS;
    }

    static VKAPI_ATTR void VKAPI_CALL destroy_swapchain(VkDevice, VkSwapchainKHR chain, const VkAllocationCallbacks*) {
        active->unsafe_release |= !active->lost && active->present_reads(chain);
        active->live_chains.erase(chain);
        ++active->destroyed_chains;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL images(VkDevice, VkSwapchainKHR chain, uint32_t* count, VkImage* out) {
        *count = image_count;
        if (out != nullptr) {
            for (uint32_t index = 0; index < image_count; ++index)
                out[index] = image(index, chain);
        }
        return VK_SUCCESS;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL create_view(VkDevice, const VkImageViewCreateInfo* desc,
                                                      const VkAllocationCallbacks*, VkImageView* out) {
        const auto result = std::exchange(active->next_view_result, VK_SUCCESS);
        if (result == VK_SUCCESS)
            *out = image_view(desc->image);
        return result;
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
        active->unsafe_release |= !active->lost && (handle == active->held_acquire || active->present_reads(handle));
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
            if (change.newLayout == VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL && change.image != orphan_image())
                commands.transitioned = change.image;
            if (change.image == commands.transitioned || change.image == commands.copied)
                commands.final_layout = change.newLayout;
        }
    }

    static VKAPI_ATTR void VKAPI_CALL begin_rendering(VkCommandBuffer list, const VkRenderingInfo* rendering) {
        auto& commands = active->recordings.at(list);
        commands.pass_active = true;
        if (rendering->colorAttachmentCount != 1)
            return;
        commands.view = rendering->pColorAttachments[0].imageView;
        commands.cleared = rendering->pColorAttachments[0].loadOp == VK_ATTACHMENT_LOAD_OP_CLEAR;
        if (commands.cleared)
            commands.clear_color = rendering->pColorAttachments[0].clearValue.color;
    }

    static VKAPI_ATTR void VKAPI_CALL end_rendering(VkCommandBuffer list) {
        active->recordings.at(list).pass_active = false;
    }

    static VKAPI_ATTR void VKAPI_CALL copy_image(VkCommandBuffer list, VkImage source, VkImageLayout layout,
                                                 VkImage destination, VkImageLayout, uint32_t, const VkImageCopy*) {
        auto& commands = active->recordings.at(list);
        commands.copied = source;
        commands.copy_destination = destination;
        if (!commands.pass_active && commands.cleared && commands.transitioned == source &&
            commands.final_layout == layout && layout == VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL)
            commands.copied_color = commands.clear_color;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL create_sampler(VkDevice, const VkSamplerCreateInfo*,
                                                         const VkAllocationCallbacks*, VkSampler* out) {
        *out = window_token<VkSampler>(600);
        return VK_SUCCESS;
    }

    static VKAPI_ATTR void VKAPI_CALL destroy_sampler(VkDevice, VkSampler, const VkAllocationCallbacks*) {}

    static VKAPI_ATTR VkResult VKAPI_CALL create_orphan(VkDevice, const VkImageCreateInfo*,
                                                        const VkAllocationCallbacks*, VkImage* out) {
        *out = orphan_image();
        return VK_SUCCESS;
    }

    static VKAPI_ATTR void VKAPI_CALL destroy_orphan(VkDevice, VkImage, const VkAllocationCallbacks*) {}

    static VKAPI_ATTR void VKAPI_CALL orphan_requirements(VkDevice, VkImage, VkMemoryRequirements* out) {
        *out = {256, 64, 1};
    }

    static VKAPI_ATTR void VKAPI_CALL orphan_requirements2(VkDevice device, const VkImageMemoryRequirementsInfo2* info,
                                                           VkMemoryRequirements2* out) {
        orphan_requirements(device, info->image, &out->memoryRequirements);
    }

    static VKAPI_ATTR VkResult VKAPI_CALL allocate_memory(VkDevice, const VkMemoryAllocateInfo*,
                                                          const VkAllocationCallbacks*, VkDeviceMemory* out) {
        *out = window_token<VkDeviceMemory>(950);
        return VK_SUCCESS;
    }

    static VKAPI_ATTR void VKAPI_CALL free_memory(VkDevice, VkDeviceMemory, const VkAllocationCallbacks*) {}

    static VKAPI_ATTR VkResult VKAPI_CALL bind_orphan(VkDevice, VkImage, VkDeviceMemory, VkDeviceSize) {
        return VK_SUCCESS;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL bind_orphan2(VkDevice, uint32_t, const VkBindImageMemoryInfo*) {
        return VK_SUCCESS;
    }

    static VKAPI_ATTR void VKAPI_CALL clear_orphan(VkCommandBuffer list, VkImage, VkImageLayout,
                                                   const VkClearColorValue*, uint32_t, const VkImageSubresourceRange*) {
        active->recordings.at(list).cleared = true;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL acquire(VkDevice, VkSwapchainKHR chain, uint64_t timeout, VkSemaphore signal,
                                                  VkFence, uint32_t* index) {
        auto& self = *active;
        if (const auto callback = std::exchange(self.on_acquire, nullptr); callback != nullptr)
            callback();
        self.acquire_timeouts.push_back(timeout);
        const auto result = std::exchange(self.next_acquire_result, VK_SUCCESS);
        if (result != VK_SUCCESS && result != VK_SUBOPTIMAL_KHR) {
            self.lost |= result == VK_ERROR_DEVICE_LOST;
            return result;
        }
        if (self.acquire_timeout)
            return timeout == 0 ? VK_NOT_READY : VK_TIMEOUT;
        if (self.poll_before_ready && timeout == 0)
            return VK_NOT_READY;
        const auto pending = self.pending_acquire_waits.find(signal);
        if ((self.final_writer != 0 && chain == self.acquired_chain) || self.acquire_signal != VK_NULL_HANDLE ||
            (pending != self.pending_acquire_waits.end() && pending->second > self.completed))
            return VK_ERROR_INITIALIZATION_FAILED;
        *index = static_cast<uint32_t>(self.acquired.size() % image_count);
        self.acquired.push_back(*index);
        for (auto& receipt : self.unfenced_presents)
            receipt.reacquired |= receipt.chain == chain && receipt.image == *index;
        self.acquire_signal = signal;
        if (self.acquired_chain != chain) {
            self.final_writer = 0;
            self.present_signal = VK_NULL_HANDLE;
        }
        self.acquired_chain = chain;
        if (std::exchange(self.hold_next_acquire, false))
            self.held_acquire = signal;
        return result;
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
        if (self.completed < required) {
            if (const auto callback = std::exchange(self.on_timeline_wait, nullptr); callback != nullptr)
                callback(required);
            else if (self.held_acquire == VK_NULL_HANDLE)
                self.completed = required;
        }
        return self.completed >= required ? VK_SUCCESS : VK_TIMEOUT;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL submit(VkQueue queue, uint32_t count, const VkSubmitInfo2* info_data,
                                                 VkFence completion) {
        auto& self = *active;
        if (count == 0 || count > 2)
            return VK_ERROR_INITIALIZATION_FAILED;
        self.submitted_queue = queue;
        VkSemaphore waited{};
        uint64_t wait_value{};
        if (info_data->waitSemaphoreInfoCount == 1) {
            waited = info_data->pWaitSemaphoreInfos[0].semaphore;
            wait_value = info_data->pWaitSemaphoreInfos[0].value;
        }
        const auto& tail = info_data[count - 1];
        if (tail.signalSemaphoreInfoCount != 1 || tail.pSignalSemaphoreInfos[0].semaphore != timeline())
            return VK_ERROR_INITIALIZATION_FAILED;
        const auto signal_value = tail.pSignalSemaphoreInfos[0].value;
        const auto publish = [&] {
            if (completion != VK_NULL_HANDLE)
                self.held_host_completion = completion;
            self.submitted = signal_value;
            if (self.complete_on_submit && self.held_acquire == VK_NULL_HANDLE)
                self.completed = self.submitted;
        };
        if (info_data->commandBufferInfoCount == 0) {
            if (count == 2) {
                if (info_data->signalSemaphoreInfoCount != 1 || tail.commandBufferInfoCount != 0 ||
                    tail.waitSemaphoreInfoCount != 0)
                    return VK_ERROR_INITIALIZATION_FAILED;
                const auto signaled = info_data->pSignalSemaphoreInfos[0].semaphore;
                if (signaled == timeline() || waited != timeline() || wait_value == 0 ||
                    wait_value != self.final_writer || self.present_signal_busy(signaled) ||
                    self.present_signal != VK_NULL_HANDLE)
                    return VK_ERROR_INITIALIZATION_FAILED;
                self.present_wait = wait_value;
                self.present_signal = signaled;
            } else if (!self.consume(waited)) {
                return VK_ERROR_INITIALIZATION_FAILED;
            }
            publish();
            return VK_SUCCESS;
        }
        const auto command_lists = std::span{info_data->pCommandBufferInfos, info_data->commandBufferInfoCount};
        const auto& render = self.recordings.at(command_lists.back().commandBuffer);
        const bool window_write = render.view != VK_NULL_HANDLE && render.view != orphan_view();
        if (window_write && self.acquired.empty())
            return VK_ERROR_INITIALIZATION_FAILED;
        if (window_write) {
            const auto index = self.acquired.back();
            const auto matched_image = image(index, self.acquired_chain);
            if (render.view != image_view(matched_image) || render.transitioned != matched_image || !render.cleared ||
                render.final_layout != VK_IMAGE_LAYOUT_PRESENT_SRC_KHR)
                return VK_ERROR_INITIALIZATION_FAILED;
            if (self.fail_writer)
                return VK_ERROR_OUT_OF_HOST_MEMORY;
            const bool first_use = std::ranges::find(self.written, render.view) == self.written.end();
            if ((command_lists.size() == 2) != first_use ||
                (first_use && self.recordings.at(command_lists.front().commandBuffer).initialized != matched_image))
                return VK_ERROR_INITIALIZATION_FAILED;
            if (self.final_writer == 0 ? !self.consume(waited) : waited != VK_NULL_HANDLE)
                return VK_ERROR_INITIALIZATION_FAILED;
            if (waited != VK_NULL_HANDLE)
                self.pending_acquire_waits.insert_or_assign(waited, signal_value);
            self.final_writer = signal_value;
            self.written.push_back(render.view);
            if (render.copied != VK_NULL_HANDLE)
                self.captured.push_back({render.copied, render.copy_destination, render.copied_color});
        } else if (waited != VK_NULL_HANDLE) {
            return VK_ERROR_INITIALIZATION_FAILED;
        }
        publish();
        return VK_SUCCESS;
    }

    bool consume(VkSemaphore waited) {
        if (waited == VK_NULL_HANDLE || waited != acquire_signal)
            return false;
        acquire_signal = VK_NULL_HANDLE;
        ++acquire_waits;
        return true;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL present(VkQueue queue, const VkPresentInfoKHR* desc) {
        auto& self = *active;
        if (const auto callback = std::exchange(self.on_present, nullptr); callback != nullptr)
            callback();
        const auto* fence = static_cast<const VkSwapchainPresentFenceInfoKHR*>(desc->pNext);
        if (desc->swapchainCount != 1 || desc->waitSemaphoreCount != 1 ||
            *desc->pWaitSemaphores != self.present_signal || self.present_signal == VK_NULL_HANDLE ||
            *desc->pSwapchains != self.acquired_chain || *desc->pImageIndices != self.acquired.back() ||
            (fence != nullptr) != self.admission.maintenance ||
            (fence != nullptr &&
             (fence->sType != VK_STRUCTURE_TYPE_SWAPCHAIN_PRESENT_FENCE_INFO_KHR || fence->swapchainCount != 1)))
            return VK_ERROR_INITIALIZATION_FAILED;
        const auto result = std::exchange(self.next_present_result, VK_SUCCESS);
        if (result == VK_ERROR_OUT_OF_HOST_MEMORY || result == VK_ERROR_OUT_OF_DEVICE_MEMORY)
            return result;
        self.lost |= result == VK_ERROR_DEVICE_LOST;
        self.presented_queue = queue;
        if (result == VK_SUCCESS || result == VK_SUBOPTIMAL_KHR)
            self.presented.push_back(*desc->pImageIndices);
        if (result != VK_ERROR_DEVICE_LOST && fence == nullptr) {
            self.unfenced_presents.push_back({self.acquired_chain, *desc->pImageIndices, self.present_signal});
        } else if (result != VK_ERROR_DEVICE_LOST) {
            const auto current = fence->pFences[0];
            const bool hold = std::exchange(self.hold_next_present, false);
            self.present_fences.at(current) = {self.acquired_chain, self.present_signal, !hold};
            if (hold)
                self.held_present = current;
        }
        self.final_writer = 0;
        self.present_signal = VK_NULL_HANDLE;
        return result;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL queue_idle(VkQueue queue) {
        auto& self = *active;
        self.idle_waits.push_back(queue);
        if (const auto callback = std::exchange(self.on_queue_idle, nullptr); callback != nullptr)
            callback();
        const auto result = std::exchange(self.next_queue_idle, VK_SUCCESS);
        self.lost |= result == VK_ERROR_DEVICE_LOST;
        if (result == VK_SUCCESS && queue == self.presented_queue)
            self.unfenced_presents.clear();
        return result;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL create_fence(VkDevice, const VkFenceCreateInfo*, const VkAllocationCallbacks*,
                                                       VkFence* fence) {
        *fence = window_token<VkFence>(++active->fence_token);
        active->present_fences.try_emplace(*fence);
        return VK_SUCCESS;
    }

    static VKAPI_ATTR void VKAPI_CALL destroy_fence(VkDevice, VkFence fence, const VkAllocationCallbacks*) {
        const auto& old = active->present_fences.at(fence);
        active->unsafe_release |= !active->lost && old.chain != VK_NULL_HANDLE && !old.completed;
        active->present_fences.erase(fence);
    }

    static VKAPI_ATTR VkResult VKAPI_CALL reset_fence(VkDevice, uint32_t count, const VkFence* fence) {
        for (const auto current : std::span{fence, count}) {
            auto& receipt = active->present_fences.at(current);
            if (receipt.chain != VK_NULL_HANDLE && !receipt.completed)
                return VK_ERROR_INITIALIZATION_FAILED;
            receipt = {};
        }
        return VK_SUCCESS;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL wait_fence(VkDevice, uint32_t count, const VkFence* fences, VkBool32,
                                                     uint64_t timeout) {
        if (timeout != 0 && active->next_fence_wait != VK_SUCCESS)
            return std::exchange(active->next_fence_wait, VK_SUCCESS);
        for (const auto fence : std::span{fences, count}) {
            if (timeout == 0 && fence == active->fail_next_fence_poll) {
                active->fail_next_fence_poll = VK_NULL_HANDLE;
                return active->fence_poll_failure;
            }
            if (!active->present_fences.at(fence).completed)
                return VK_TIMEOUT;
        }
        return VK_SUCCESS;
    }

    void complete_present() { present_fences.at(std::exchange(held_present, VK_NULL_HANDLE)).completed = true; }

    void complete_host_submission() {
        present_fences.at(std::exchange(held_host_completion, VK_NULL_HANDLE)).completed = true;
    }

    void complete_acquire() {
        held_acquire = VK_NULL_HANDLE;
        if (complete_on_submit)
            completed = submitted;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL device_idle(VkDevice device) {
        return active->held_present != VK_NULL_HANDLE ? VK_TIMEOUT : window_driver::wait_idle(device);
    }

    static std::vector<uint8_t> pipeline_cache_data() {
        VkPhysicalDeviceProperties adapter{};
        window_driver::properties(window_driver::second(), &adapter);
        VkPipelineCacheHeaderVersionOne header{
            sizeof(header), VK_PIPELINE_CACHE_HEADER_VERSION_ONE, adapter.vendorID, adapter.deviceID, {}};
        std::ranges::copy(adapter.pipelineCacheUUID, header.pipelineCacheUUID);
        std::vector<uint8_t> data(sizeof(header));
        std::memcpy(data.data(), &header, sizeof(header));
        constexpr std::string_view pipelines{"window frame driver"};
        data.insert(data.end(), pipelines.begin(), pipelines.end());
        return data;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL create_pipeline_cache(VkDevice, const VkPipelineCacheCreateInfo*,
                                                                const VkAllocationCallbacks*, VkPipelineCache* out) {
        *out = window_token<VkPipelineCache>(960);
        return VK_SUCCESS;
    }

    static VKAPI_ATTR void VKAPI_CALL destroy_pipeline_cache(VkDevice, VkPipelineCache, const VkAllocationCallbacks*) {}

    static VKAPI_ATTR VkResult VKAPI_CALL read_pipeline_cache(VkDevice, VkPipelineCache, size_t* size, void* out) {
        const auto data = pipeline_cache_data();
        if (out != nullptr && *size < data.size())
            return VK_INCOMPLETE;
        *size = data.size();
        if (out != nullptr)
            std::ranges::copy(data, static_cast<uint8_t*>(out));
        return VK_SUCCESS;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL create_query_pool(VkDevice, const VkQueryPoolCreateInfo*,
                                                            const VkAllocationCallbacks*, VkQueryPool* pool) {
        *pool = window_token<VkQueryPool>(800);
        return VK_SUCCESS;
    }

    static VKAPI_ATTR void VKAPI_CALL destroy_query_pool(VkDevice, VkQueryPool, const VkAllocationCallbacks*) {
        active->unsafe_release |= active->held_host_completion != VK_NULL_HANDLE;
    }
    static VKAPI_ATTR void VKAPI_CALL reset_queries(VkCommandBuffer, VkQueryPool, uint32_t, uint32_t) {}
    static VKAPI_ATTR void VKAPI_CALL write_timestamp(VkCommandBuffer, VkPipelineStageFlags2, VkQueryPool, uint32_t) {}

    static PFN_vkVoidFunction device_proc(std::string_view name) {
        static const std::pair<std::string_view, PFN_vkVoidFunction> commands[]{
            {"vkDeviceWaitIdle", window_driver::command(device_idle)},
            {"vkQueueWaitIdle", window_driver::command(queue_idle)},
            {"vkCreatePipelineCache", window_driver::command(create_pipeline_cache)},
            {"vkDestroyPipelineCache", window_driver::command(destroy_pipeline_cache)},
            {"vkGetPipelineCacheData", window_driver::command(read_pipeline_cache)},
            {"vkCreateQueryPool", window_driver::command(create_query_pool)},
            {"vkDestroyQueryPool", window_driver::command(destroy_query_pool)},
            {"vkCmdResetQueryPool", window_driver::command(reset_queries)},
            {"vkCmdWriteTimestamp2", window_driver::command(write_timestamp)},
            {"vkAcquireNextImageKHR", window_driver::command(acquire)},
            {"vkGetSemaphoreCounterValue", window_driver::command(completion)},
            {"vkWaitSemaphores", window_driver::command(wait_for_completion)},
            {"vkQueueSubmit2", window_driver::command(submit)},
            {"vkQueuePresentKHR", window_driver::command(present)},
            {"vkCreateSwapchainKHR", window_driver::command(create_swapchain)},
            {"vkCreateFence", window_driver::command(create_fence)},
            {"vkDestroyFence", window_driver::command(destroy_fence)},
            {"vkResetFences", window_driver::command(reset_fence)},
            {"vkWaitForFences", window_driver::command(wait_fence)},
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
            {"vkCmdCopyImage", window_driver::command(copy_image)},
            {"vkCreateSampler", window_driver::command(create_sampler)},
            {"vkDestroySampler", window_driver::command(destroy_sampler)},
            {"vkCreateImage", window_driver::command(create_orphan)},
            {"vkDestroyImage", window_driver::command(destroy_orphan)},
            {"vkGetImageMemoryRequirements", window_driver::command(orphan_requirements)},
            {"vkGetImageMemoryRequirements2", window_driver::command(orphan_requirements2)},
            {"vkAllocateMemory", window_driver::command(allocate_memory)},
            {"vkFreeMemory", window_driver::command(free_memory)},
            {"vkBindImageMemory", window_driver::command(bind_orphan)},
            {"vkBindImageMemory2", window_driver::command(bind_orphan2)},
            {"vkCmdClearColorImage", window_driver::command(clear_orphan)},
        };
        const auto found = std::ranges::find(commands, name, &std::pair<std::string_view, PFN_vkVoidFunction>::first);
        return found != std::end(commands) ? found->second : nullptr;
    }

    static PFN_vkVoidFunction instance_proc(std::string_view name) {
        return name == "vkGetPhysicalDeviceSurfaceCapabilitiesKHR" ? window_driver::command(capabilities) : nullptr;
    }
};

} // namespace khaoz::gpu::test
