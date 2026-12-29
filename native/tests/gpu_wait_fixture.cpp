#include "gpu/abi_u32.hpp"
#include "gpu_buffer_lifetime_observer.hpp"
#include "gpu_fixture_control.hpp"
#include "gpu_held_submission.hpp"
#include "gpu_material_sampler_observer.hpp"
#include "gpu_mipmap_observer.hpp"
#include "gpu_pipeline_executable_profile.hpp"
#include "gpu_portability_profile.hpp"
#include "gpu_present_fence_profile.hpp"
#include "gpu_recorded_command_witness.hpp"
#include "gpu_release_observer.hpp"
#include "gpu_setup_lifetime_observer.hpp"
#include "gpu_timestamp_wait_profile.hpp"
#include "gpu_upload_lifetime.hpp"
#include "gpu_wait_system_loader.hpp"

#include <algorithm>
#include <array>
#include <atomic>
#include <bit>
#include <condition_variable>
#include <cstddef>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <list>
#include <mutex>
#include <new>
#include <optional>
#include <set>
#include <span>
#include <string_view>
#include <tuple>
#include <utility>
#include <vector>

namespace {

struct instance_state {
    VkInstance instance{};
    std::vector<VkPhysicalDevice> physical_devices;
};

struct submission_completion {
    VkSemaphore semaphore{};
    uint64_t value{};
};

struct device_state {
    VkDevice device{};
    VkInstance instance{};
    std::vector<VkQueue> queues;
    std::list<khaoz::gpu::test::held_submission> held;
    uint64_t accepted{};
    bool lost{};
    bool invalidated{};
    submission_completion first_completion;
    submission_completion last_completion;
};

std::vector<instance_state> live_instances;
std::vector<device_state> live_devices;
std::mutex control;
std::mutex queue_calls;
std::condition_variable changed;

struct driver_pause {
    bool held{};
    bool entered{};

    void arm() {
        held = true;
        entered = false;
    }

    void park() {
        std::unique_lock lock(control);
        if (!held)
            return;
        entered = true;
        changed.notify_all();
        changed.wait(lock, [&] { return !held; });
    }

    void await(std::unique_lock<std::mutex>& lock) {
        changed.wait(lock, [&] { return entered || !held; });
    }

    void release() {
        held = false;
        changed.notify_all();
    }
};

driver_pause setup_end_pause;
driver_pause staging_destroy_pause;
driver_pause staging_map_pause;

enum class buffer_read : uint8_t { uniform, vertex, index };

struct buffer_write_observer {
    VkCommandBuffer command{};
    std::vector<VkBufferMemoryBarrier2> barriers;
    std::vector<VkMemoryBarrier2> memory_barriers;
    gpu_fixture_buffer_write result{};
    buffer_read read{};
    bool armed{};
};
buffer_write_observer write_observer;

enum class readback_state : uint8_t { unseen, copied, host_ordered };

struct readback_observer {
    VkCommandBuffer command{};
    VkBuffer destination{};
    readback_state state{};
    bool armed{};

    void copied(VkCommandBuffer recorded, VkBuffer target) {
        if (!armed)
            return;
        command = recorded;
        destination = target;
        state = readback_state::copied;
    }

    template <class Barrier> void ordered(VkCommandBuffer recorded, std::span<const Barrier> barriers) {
        if (recorded != command || state != readback_state::copied)
            return;
        constexpr auto stages = VK_PIPELINE_STAGE_2_COPY_BIT | VK_PIPELINE_STAGE_2_ALL_TRANSFER_BIT;
        for (const auto& barrier : barriers) {
            if constexpr (requires { barrier.buffer; }) {
                if (barrier.buffer != destination)
                    continue;
            }
            if ((barrier.srcStageMask & stages) != 0 && (barrier.srcAccessMask & VK_ACCESS_2_TRANSFER_WRITE_BIT) != 0 &&
                (barrier.dstStageMask & VK_PIPELINE_STAGE_2_HOST_BIT) != 0 &&
                (barrier.dstAccessMask & VK_ACCESS_2_HOST_READ_BIT) != 0)
                state = readback_state::host_ordered;
        }
    }
};
readback_observer readback;
bool hidden_coherent_memory{};
uint32_t invalidated_ranges{};
struct geometry_lifetime_observer {
    VkBuffer vertex{};
    VkBuffer index{};
    gpu_fixture_geometry_lifetime lifetime{};
    bool armed{};
};
geometry_lifetime_observer geometry_observer;
khaoz::gpu::test::buffer_lifetime_observer transfer_source;
khaoz::gpu::test::buffer_lifetime_observer upload_target;
khaoz::gpu::test::setup_lifetime_observer setup_texture;
bool legacy_dispatch{};
khaoz::gpu::test::recorded_command_witness recorded_commands;
uint32_t begun_renderings{};
khaoz::gpu::test::release_observer releases;
khaoz::gpu::test::upload_lifetime upload;
bool update_returned{};
std::thread::id teardown_thread;
bool retirement_entered{};
bool permit_retirement{};
bool lose_submit{};
bool lose_command_pool{};
std::atomic_bool lose_counter{};
bool fail_idle{};
bool hold_idle{};
bool idle_entered{};
bool hold_wait{};
bool wait_entered{};
std::optional<VkResult> no_devices;
bool reject_adapters{};
bool reject_next_adapters{};
bool limit_adapter_version{};
bool limit_next_adapter_version{};
bool require_sync_validation{};
bool require_validation_off{};
bool hold_submit{};
bool hold_buffer_destroy{};
bool buffer_destroy_entered{};
bool submit_entered{};
bool report_during_submit{};
bool release_only_waited_submissions{};
bool disable_next_float_controls{};
bool disable_float_controls{};
bool hold_shader_creation{};
bool shader_creation_entered{};
bool fail_shader_creation{};
bool refuse_cache_seed{};
VkPipelineCache graphics_cache{};
VkPipelineCache compute_cache{};
bool fail_device_creation{};
bool fail_instance_version{};
bool omit_instance_version{};
bool limit_instance_version{};
bool report_supported_version{};
bool omit_create_instance{};
bool omit_instance_extensions{};
bool omit_instance_layers{};
bool fail_instance_creation{};
bool observe_shader_modes{};
bool hold_descriptor_allocation{};
bool descriptor_allocation_entered{};
bool fail_descriptor_free{};
bool observe_image_uploads{};
std::set<VkImage> uploaded_images;
std::optional<khaoz::gpu::test::material_sampler_observer> material_samplers;
bool limit_next_pipeline_descriptors{};
bool limit_pipeline_descriptors{};
bool hold_compute_recording{};
bool compute_recording_entered{};
enum class compute_limit : uint8_t { none, dynamic_uniforms, stage_images, layout_images };
compute_limit next_compute_limit{};
compute_limit active_compute_limit{};
bool disable_next_bgra8_blending{};
bool disable_bgra8_blending{};
bool next_attachment_profile{};
bool attachment_profile{};
bool limit_next_color_attachments{};
bool limit_color_attachments{};
gpu_fixture_live_objects live_objects{};
uint32_t live_samplers{};
uint32_t live_buffers{};
uint32_t submissions{};
bool limit_next_fragment_storage{};
bool limit_fragment_storage{};
bool disable_next_timestamps{};
bool disable_timestamps{};
VkFormatFeatureFlags next_denied_mipmap_feature{};
VkFormatFeatureFlags denied_mipmap_feature{};
bool deny_next_mip_transfer_chain{};
bool deny_mip_transfer_chain{};
bool deny_next_sampled_storage_combination{};
bool deny_sampled_storage_combination{};
bool deny_next_cube_arrays{};
bool deny_cube_arrays{};
bool allow_null_device_lookups{};
bool advertise_next_four_samples{};
bool advertise_four_samples{};
struct creation_kind {
    uint32_t requests;
    unsigned until_failure;
    bool fails_twice;

    bool refuse() {
        ++requests;
        if (until_failure == 0)
            return false;
        --until_failure;
        if (until_failure != 0)
            return false;
        if (std::exchange(fails_twice, false))
            until_failure = 1;
        return true;
    }
};
creation_kind image_creations{};
creation_kind buffer_creations{};
creation_kind submission_requests{};
creation_kind descriptor_creations{};
creation_kind pipeline_creations{};
creation_kind sampler_creations{};
khaoz::gpu::test::mipmap_observer mipmaps;
khaoz::gpu::test::portability_profile portability;
khaoz::gpu::test::pipeline_executable_profile executables;
khaoz::gpu::test::timestamp_wait_profile timestamps;
bool hold_counter{};
bool return_fault_after_counter{};
bool counter_entered{};
bool lose_timestamp_read{};
struct shader_modes {
    uint32_t observed;
    uint32_t precise;
};
shader_modes shader_modes_seen{};
std::vector<uint32_t> compute_shader_words;
gpu_fixture_pipeline_info last_pipeline{};
gpu_fixture_depth_rendering last_depth_rendering{};
gpu_fixture_attachment_initialization last_attachment_initialization{};
VkImageView last_depth_view{};

struct fixture_message {
    int32_t number;
    const char* name;
    const char* text;
};
constexpr fixture_message requested_error{42, "KE-fixture-message", "The GPU fixture emitted a validation error."};
void report_validation_error(VkInstance instance, const fixture_message& message = requested_error);

void await_permission(std::unique_lock<std::mutex>& lock) {
    if (!hold_wait)
        return;
    wait_entered = true;
    changed.notify_all();
    changed.wait(lock, [] { return !hold_wait; });
}

template <class Target, class Source> Target entry_point(Source address) {
    // Vulkan dispatch returns erased function pointers for the named Vulkan signatures.
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
    return reinterpret_cast<Target>(address);
}

const khaoz::gpu::test::wait_system_loader& system_driver() {
    static const khaoz::gpu::test::wait_system_loader driver;
    return driver;
}

template <class F> F find(VkDevice device, const char* name) {
    return entry_point<F>(system_driver().device(device, name));
}

template <class F> F find_instance(VkInstance instance, const char* name) {
    return entry_point<F>(system_driver().instance(instance, name));
}

// Exported loader trampolines dispatch through the handle passed to the call.
template <class F> F trampoline(const char* name) { return system_driver().symbol<F>(name); }

auto lookup_device(VkDevice device) { return std::ranges::find(live_devices, device, &device_state::device); }

auto lookup_queue(VkQueue queue) {
    return std::ranges::find_if(live_devices, [queue](const device_state& owner) {
        return std::ranges::find(owner.queues, queue) != owner.queues.end();
    });
}

VkResult lose_device(VkDevice device) {
    if (const auto owner = lookup_device(device); owner != live_devices.end()) {
        owner->lost = true;
        releases.lose(owner->last_completion.semaphore);
    }
    return VK_ERROR_DEVICE_LOST;
}

void require_completed(VkDevice device, const void* resource) {
    const auto early = releases.destroy(resource);
    const auto owner = lookup_device(device);
    if (!early || owner == live_devices.end())
        return;
    // A deferred call may contain a handle that the driver can no longer dispatch.
    owner->invalidated = !owner->held.empty();
    std::array<char, 160> text{};
    std::snprintf(text.data(), text.size(),
                  "The library destroyed a resource that submission %llu uses. It has seen %llu complete.",
                  static_cast<unsigned long long>(early->submission),
                  static_cast<unsigned long long>(early->completed));
    report_validation_error(owner->instance, {43, "KE-fixture-early-release", text.data()});
}

bool report_held_fence(const device_state& owner, std::span<const VkFence> fences, const char* message) {
    if (owner.lost || owner.invalidated)
        return false;
    const auto uses_fence = [fences](const auto& work) {
        return work.fence() != VK_NULL_HANDLE && std::ranges::find(fences, work.fence()) != fences.end();
    };
    if (std::ranges::none_of(owner.held, uses_fence))
        return false;
    report_validation_error(owner.instance, {44, "KE-fixture-held-fence", message});
    return true;
}

VkResult release(device_state& owner, uint64_t cutoff) {
    if (owner.lost || owner.invalidated)
        return lose_device(owner.device);
    const auto submit = trampoline<PFN_vkQueueSubmit2>("vkQueueSubmit2");
    while (!owner.held.empty() && owner.accepted - owner.held.size() < cutoff) {
        const auto result = owner.held.front().send(submit);
        if (result == VK_ERROR_DEVICE_LOST)
            return lose_device(owner.device);
        if (result != VK_SUCCESS)
            return result;
        owner.held.pop_front();
    }
    return VK_SUCCESS;
}

template <class Matches> VkResult release_through(device_state& owner, Matches matches) {
    const auto end = owner.held.rend();
    const auto last = std::find_if(owner.held.rbegin(), end, matches);
    return last == end
               ? VK_SUCCESS
               : release(owner, owner.accepted - static_cast<uint64_t>(std::distance(owner.held.rbegin(), last)));
}

void record_queue(VkDevice device, VkQueue queue) {
    if (queue == VK_NULL_HANDLE)
        return;
    std::lock_guard lock(control);
    const auto owner = lookup_device(device);
    if (owner != live_devices.end() && std::ranges::find(owner->queues, queue) == owner->queues.end())
        owner->queues.push_back(queue);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Vulkan fixes the dispatch parameter order.
VKAPI_ATTR void VKAPI_CALL get_queue(VkDevice device, uint32_t family, uint32_t index, VkQueue* queue) {
    find<PFN_vkGetDeviceQueue>(device, "vkGetDeviceQueue")(device, family, index, queue);
    record_queue(device, *queue);
}

VKAPI_ATTR void VKAPI_CALL get_queue2(VkDevice device, const VkDeviceQueueInfo2* info, VkQueue* queue) {
    find<PFN_vkGetDeviceQueue2>(device, "vkGetDeviceQueue2")(device, info, queue);
    record_queue(device, *queue);
}

VKAPI_ATTR VkResult VKAPI_CALL submit(VkQueue queue, uint32_t count, const VkSubmitInfo2* submits, VkFence fence) {
    std::unique_lock lock(control);
    if (hold_submit) {
        submit_entered = true;
        changed.notify_all();
        changed.wait(lock, [] { return !hold_submit; });
    }
    const auto owner = lookup_queue(queue);
    // An injected failure would hide the misuse.
    if (owner != live_devices.end() && fence != VK_NULL_HANDLE &&
        report_held_fence(*owner, {&fence, 1}, "The library resubmitted a fence used by a held submission."))
        return VK_ERROR_VALIDATION_FAILED_EXT;
    if (upload.result != VK_SUCCESS)
        return std::exchange(upload.result, VK_SUCCESS);
    if (submission_requests.refuse())
        return VK_ERROR_OUT_OF_HOST_MEMORY;
    if (owner == live_devices.end())
        return VK_ERROR_INITIALIZATION_FAILED;
    if (std::exchange(report_during_submit, false))
        report_validation_error(owner->instance);
    if (count != 1 || !khaoz::gpu::test::held_submission::supports(*submits))
        return VK_ERROR_INITIALIZATION_FAILED;
    try {
        owner->held.emplace_back(queue, fence, *submits);
    } catch (const std::bad_alloc&) {
        return VK_ERROR_OUT_OF_HOST_MEMORY;
    }
    ++owner->accepted;
    ++submissions;
    const auto commands = std::span{submits->pCommandBufferInfos, submits->commandBufferInfoCount};
    setup_texture.submit(commands);
    if (submits->signalSemaphoreInfoCount != 0) {
        const auto& completion = submits->pSignalSemaphoreInfos[0];
        releases.submit(commands, completion);
        owner->last_completion = {completion.semaphore, completion.value};
        if (owner->accepted == 1)
            owner->first_completion = owner->last_completion;
    }
    return std::exchange(lose_submit, false) ? lose_device(owner->device) : VK_SUCCESS;
}

VKAPI_ATTR VkResult VKAPI_CALL submit_legacy(VkQueue queue, uint32_t count, const VkSubmitInfo* submits,
                                             VkFence fence) {
    if (count != 1)
        return VK_ERROR_INITIALIZATION_FAILED;
    const auto* values = static_cast<const VkTimelineSemaphoreSubmitInfo*>(submits->pNext);
    if (submits->waitSemaphoreCount != 0 || submits->commandBufferCount != 1 || submits->signalSemaphoreCount != 1 ||
        values == nullptr || values->sType != VK_STRUCTURE_TYPE_TIMELINE_SEMAPHORE_SUBMIT_INFO ||
        values->signalSemaphoreValueCount != 1)
        return VK_ERROR_INITIALIZATION_FAILED;

    auto command = VkCommandBufferSubmitInfo{};
    command.sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_SUBMIT_INFO;
    command.commandBuffer = submits->pCommandBuffers[0];
    auto completion = VkSemaphoreSubmitInfo{};
    completion.sType = VK_STRUCTURE_TYPE_SEMAPHORE_SUBMIT_INFO;
    completion.semaphore = submits->pSignalSemaphores[0];
    completion.value = values->pSignalSemaphoreValues[0];
    completion.stageMask = VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT;
    auto work = VkSubmitInfo2{};
    work.sType = VK_STRUCTURE_TYPE_SUBMIT_INFO_2;
    work.commandBufferInfoCount = 1;
    work.pCommandBufferInfos = &command;
    work.signalSemaphoreInfoCount = 1;
    work.pSignalSemaphoreInfos = &completion;
    return submit(queue, 1, &work, fence);
}

VKAPI_ATTR VkResult VKAPI_CALL wait(VkDevice device, const VkSemaphoreWaitInfo* info, uint64_t timeout) {
    if (timeout != 0) {
        {
            std::unique_lock lock(control);
            await_permission(lock);
        }
        const std::lock_guard queue_lock(queue_calls);
        std::unique_lock lock(control);
        const auto owner = lookup_device(device);
        if (owner == live_devices.end())
            return VK_ERROR_INITIALIZATION_FAILED;
        const uint64_t cutoff = release_only_waited_submissions ? info->pValues[0] : owner->accepted;
        const auto result = release(*owner, cutoff);
        if (result != VK_SUCCESS)
            return result;
    }
    const auto status = find<PFN_vkWaitSemaphores>(device, "vkWaitSemaphores")(device, info, timeout);
    if (status == VK_SUCCESS) {
        const std::lock_guard lock(control);
        for (uint32_t i = 0; i < info->semaphoreCount; ++i)
            releases.complete(info->pSemaphores[i], info->pValues[i]);
    }
    return status;
}

VKAPI_ATTR VkResult VKAPI_CALL counter(VkDevice device, VkSemaphore semaphore, uint64_t* value) {
    {
        std::unique_lock lock(control);
        if (hold_counter && !counter_entered) {
            counter_entered = true;
            changed.notify_all();
            changed.wait(lock, [] { return !hold_counter; });
            if (return_fault_after_counter)
                return lose_device(device);
        }
        if (lose_counter.exchange(false))
            return lose_device(device);
    }
    const auto status =
        find<PFN_vkGetSemaphoreCounterValue>(device, "vkGetSemaphoreCounterValue")(device, semaphore, value);
    if (status == VK_SUCCESS) {
        const std::lock_guard lock(control);
        releases.complete(semaphore, *value);
    }
    return status;
}

VKAPI_ATTR VkResult VKAPI_CALL idle(VkDevice device) {
    {
        std::unique_lock lock(control);
        if (std::exchange(fail_idle, false))
            return VK_ERROR_OUT_OF_HOST_MEMORY;
        if (hold_idle) {
            idle_entered = true;
            changed.notify_all();
            changed.wait(lock, [] { return !hold_idle; });
        }
        await_permission(lock);
    }
    const std::lock_guard queue_lock(queue_calls);
    submission_completion cutoff{};
    VkResult released{};
    {
        const std::lock_guard lock(control);
        const auto owner = lookup_device(device);
        if (owner == live_devices.end())
            return VK_ERROR_INITIALIZATION_FAILED;
        released = release(*owner, owner->accepted);
        if (released != VK_SUCCESS && released != VK_ERROR_DEVICE_LOST)
            return released;
        cutoff = owner->last_completion;
    }
    const auto status = find<PFN_vkDeviceWaitIdle>(device, "vkDeviceWaitIdle")(device);
    if (status == VK_SUCCESS && released == VK_SUCCESS) {
        std::lock_guard lock(control);
        releases.complete(cutoff.semaphore, cutoff.value);
        timestamps.idle();
    }
    return released == VK_SUCCESS ? status : released;
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Vulkan fixes the dispatch parameter order.
VKAPI_ATTR VkResult VKAPI_CALL wait_fences(VkDevice device, uint32_t count, const VkFence* fences, VkBool32 all,
                                           uint64_t timeout) {
    if (timeout != 0) {
        const std::lock_guard queue_lock(queue_calls);
        const std::lock_guard lock(control);
        const auto owner = lookup_device(device);
        if (owner == live_devices.end())
            return VK_ERROR_INITIALIZATION_FAILED;
        const auto waiting = std::span{fences, count};
        const auto result = release_through(
            *owner, [&](const auto& work) { return std::ranges::find(waiting, work.fence()) != waiting.end(); });
        if (result != VK_SUCCESS)
            return result;
    }
    return find<PFN_vkWaitForFences>(device, "vkWaitForFences")(device, count, fences, all, timeout);
}

VKAPI_ATTR VkResult VKAPI_CALL reset_fences(VkDevice device, uint32_t count, const VkFence* fences) {
    {
        const std::lock_guard lock(control);
        const auto owner = lookup_device(device);
        if (owner != live_devices.end() &&
            report_held_fence(*owner, {fences, count}, "The library reset a fence used by a held submission."))
            return VK_ERROR_VALIDATION_FAILED_EXT;
    }
    return find<PFN_vkResetFences>(device, "vkResetFences")(device, count, fences);
}

VKAPI_ATTR void VKAPI_CALL destroy_fence(VkDevice device, VkFence fence, const VkAllocationCallbacks* allocator) {
    {
        const std::lock_guard lock(control);
        const auto owner = lookup_device(device);
        if (owner != live_devices.end() &&
            report_held_fence(*owner, {&fence, 1}, "The library destroyed a fence used by a held submission."))
            owner->invalidated = true;
    }
    find<PFN_vkDestroyFence>(device, "vkDestroyFence")(device, fence, allocator);
}

VKAPI_ATTR VkResult VKAPI_CALL idle_queue(VkQueue queue) {
    const std::lock_guard queue_lock(queue_calls);
    {
        const std::lock_guard lock(control);
        const auto owner = lookup_queue(queue);
        if (owner == live_devices.end())
            return VK_ERROR_INITIALIZATION_FAILED;
        const auto result = release_through(*owner, [queue](const auto& work) { return work.queue() == queue; });
        if (result != VK_SUCCESS)
            return result;
    }
    return trampoline<PFN_vkQueueWaitIdle>("vkQueueWaitIdle")(queue);
}

VKAPI_ATTR void VKAPI_CALL destroy(VkDevice device, const VkAllocationCallbacks* allocator) {
    const std::lock_guard queue_lock(queue_calls);
    {
        std::lock_guard lock(control);
        const auto owner = lookup_device(device);
        if (owner == live_devices.end())
            return;
        releases.destroy_timeline(owner->last_completion.semaphore);
        live_devices.erase(owner);
    }
    find<PFN_vkDestroyDevice>(device, "vkDestroyDevice")(device, allocator);
    const std::lock_guard lock(control);
    ++upload.state.device_destroys;
    if (teardown_thread == std::this_thread::get_id())
        teardown_thread = {};
    if (live_devices.empty()) {
        timestamps.reset();
        lose_counter = false;
        release_only_waited_submissions = false;
        observe_shader_modes = false;
    }
}

void report_validation_error(VkInstance instance, const fixture_message& message) {
    if (instance == VK_NULL_HANDLE)
        return;
    const auto emit = find_instance<PFN_vkSubmitDebugUtilsMessageEXT>(instance, "vkSubmitDebugUtilsMessageEXT");
    if (emit == nullptr)
        return;
    VkDebugUtilsMessengerCallbackDataEXT diagnostic{};
    diagnostic.sType = VK_STRUCTURE_TYPE_DEBUG_UTILS_MESSENGER_CALLBACK_DATA_EXT;
    diagnostic.messageIdNumber = message.number;
    diagnostic.pMessageIdName = message.name;
    diagnostic.pMessage = message.text;
    emit(instance, VK_DEBUG_UTILS_MESSAGE_SEVERITY_ERROR_BIT_EXT, VK_DEBUG_UTILS_MESSAGE_TYPE_VALIDATION_BIT_EXT,
         &diagnostic);
}

VKAPI_ATTR VkResult VKAPI_CALL enumerate_devices(VkInstance instance, uint32_t* count, VkPhysicalDevice* devices) {
    {
        std::lock_guard lock(control);
        if (const auto answer = std::exchange(no_devices, std::nullopt)) {
            *count = 0;
            return *answer;
        }
    }
    const auto enumerate = find_instance<PFN_vkEnumeratePhysicalDevices>(instance, "vkEnumeratePhysicalDevices");
    const auto status = enumerate(instance, count, devices);
    if (devices != nullptr && (status == VK_SUCCESS || status == VK_INCOMPLETE)) {
        std::lock_guard lock(control);
        const auto owner = std::ranges::find(live_instances, instance, &instance_state::instance);
        if (owner != live_instances.end()) {
            auto& physical = owner->physical_devices;
            try {
                for (const auto device : std::span{devices, *count}) {
                    if (std::ranges::find(physical, device) == physical.end())
                        physical.push_back(device);
                }
            } catch (const std::bad_alloc&) {
                return VK_ERROR_OUT_OF_HOST_MEMORY;
            }
        }
    }
    return status;
}

VKAPI_ATTR void VKAPI_CALL features(VkPhysicalDevice device, VkPhysicalDeviceFeatures2* features) {
    const auto query = trampoline<PFN_vkGetPhysicalDeviceFeatures2>("vkGetPhysicalDeviceFeatures2");
    query(device, features);
    portability.apply(device, *features);
    if (deny_cube_arrays)
        features->features.imageCubeArray = VK_FALSE;
    executables.features(*features);
    if (!reject_adapters)
        return;
    for (auto* extension = static_cast<VkBaseOutStructure*>(features->pNext); extension != nullptr;
         extension = extension->pNext) {
        if (extension->sType == VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_2_FEATURES) {
            // Vulkan pNext headers identify the concrete structure before it is accessed.
            // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
            reinterpret_cast<VkPhysicalDeviceVulkan12Features*>(extension)->timelineSemaphore = VK_FALSE;
        }
    }
}

VKAPI_ATTR void VKAPI_CALL core_features(VkPhysicalDevice device, VkPhysicalDeviceFeatures* features_out) {
    const auto query = trampoline<PFN_vkGetPhysicalDeviceFeatures>("vkGetPhysicalDeviceFeatures");
    query(device, features_out);
    if (deny_cube_arrays)
        features_out->imageCubeArray = VK_FALSE;
}

VKAPI_ATTR void VKAPI_CALL properties(VkPhysicalDevice device, VkPhysicalDeviceProperties2* properties_out) {
    const auto query = trampoline<PFN_vkGetPhysicalDeviceProperties2>("vkGetPhysicalDeviceProperties2");
    query(device, properties_out);
    if (limit_adapter_version)
        properties_out->properties.apiVersion = VK_API_VERSION_1_2;
    for (auto* extension = static_cast<VkBaseOutStructure*>(properties_out->pNext); extension != nullptr;
         extension = extension->pNext) {
        if (timestamps.needs_idle() && extension->sType == VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_DRIVER_PROPERTIES) {
            // Vulkan identifies the concrete property structure by its pNext tag.
            // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
            reinterpret_cast<VkPhysicalDeviceDriverProperties*>(extension)->driverID = VK_DRIVER_ID_MOLTENVK;
        }
        if (disable_float_controls && extension->sType == VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_FLOAT_CONTROLS_PROPERTIES) {
            // Vulkan pNext headers identify the concrete structure before it is accessed.
            // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
            reinterpret_cast<VkPhysicalDeviceFloatControlsProperties*>(extension)
                ->shaderSignedZeroInfNanPreserveFloat32 = VK_FALSE;
        }
    }
    portability.apply(*properties_out);
}

VKAPI_ATTR void VKAPI_CALL core_properties(VkPhysicalDevice device, VkPhysicalDeviceProperties* result) {
    const auto query = trampoline<PFN_vkGetPhysicalDeviceProperties>("vkGetPhysicalDeviceProperties");
    query(device, result);
    portability.apply(*result);
    if (limit_adapter_version)
        result->apiVersion = VK_API_VERSION_1_2;
    if (advertise_four_samples) {
        constexpr auto four = khaoz::gpu::abi_u32(VK_SAMPLE_COUNT_4_BIT);
        result->limits.framebufferColorSampleCounts |= four;
        result->limits.framebufferDepthSampleCounts |= four;
        result->limits.framebufferStencilSampleCounts |= four;
    }
    if (attachment_profile) {
        result->limits.framebufferColorSampleCounts |= khaoz::gpu::abi_u32(VK_SAMPLE_COUNT_4_BIT);
        result->limits.maxFramebufferWidth = 2;
        result->limits.maxFramebufferHeight = 3;
        result->limits.maxColorAttachments = 2;
    }
    if (limit_color_attachments)
        result->limits.maxColorAttachments = std::min(result->limits.maxColorAttachments, uint32_t{4});
    if (limit_fragment_storage)
        result->limits.maxPerStageDescriptorStorageBuffers = 2;
    if (disable_timestamps)
        result->limits.timestampPeriod = 0.0F;
    if (limit_pipeline_descriptors) {
        result->limits.maxPerStageDescriptorSamplers = 1;
        result->limits.maxPerStageResources = 2;
        result->limits.maxDescriptorSetStorageBuffers = 1;
        result->limits.maxDescriptorSetUniformBuffers = 1;
    }
    switch (active_compute_limit) {
    case compute_limit::dynamic_uniforms:
        result->limits.maxDescriptorSetUniformBuffersDynamic = 1;
        break;
    case compute_limit::stage_images:
        result->limits.maxPerStageDescriptorStorageImages = 1;
        break;
    case compute_limit::layout_images:
        result->limits.maxDescriptorSetStorageImages = 1;
        break;
    case compute_limit::none:
        break;
    }
}

VKAPI_ATTR void VKAPI_CALL format_properties(VkPhysicalDevice device, VkFormat format, VkFormatProperties* result) {
    const auto query = trampoline<PFN_vkGetPhysicalDeviceFormatProperties>("vkGetPhysicalDeviceFormatProperties");
    query(device, format, result);
    if (format == VK_FORMAT_R8G8B8A8_UNORM)
        result->optimalTilingFeatures &= ~denied_mipmap_feature;
    if (disable_bgra8_blending && format == VK_FORMAT_B8G8R8A8_UNORM)
        result->optimalTilingFeatures &= ~khaoz::gpu::abi_u32(VK_FORMAT_FEATURE_COLOR_ATTACHMENT_BLEND_BIT);
}

VKAPI_ATTR VkResult VKAPI_CALL image_format_properties(VkPhysicalDevice device, VkFormat format, VkImageType type,
                                                       VkImageTiling tiling, VkImageUsageFlags usage,
                                                       VkImageCreateFlags flags, VkImageFormatProperties* result) {
    const auto query =
        trampoline<PFN_vkGetPhysicalDeviceImageFormatProperties>("vkGetPhysicalDeviceImageFormatProperties");
    const auto color = khaoz::gpu::abi_u32(VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT);
    const auto depth = khaoz::gpu::abi_u32(VK_IMAGE_USAGE_DEPTH_STENCIL_ATTACHMENT_BIT);
    const auto sampled = khaoz::gpu::abi_u32(VK_IMAGE_USAGE_SAMPLED_BIT);
    const auto transfer_destination = khaoz::gpu::abi_u32(VK_IMAGE_USAGE_TRANSFER_DST_BIT);
    const auto storage = khaoz::gpu::abi_u32(VK_IMAGE_USAGE_STORAGE_BIT);
    if (deny_sampled_storage_combination && format == VK_FORMAT_R8G8B8A8_UNORM &&
        (usage & (sampled | storage)) == (sampled | storage))
        return VK_ERROR_FORMAT_NOT_SUPPORTED;
    if (attachment_profile && format == VK_FORMAT_R8_UNORM && (usage & color) != 0)
        return VK_ERROR_FORMAT_NOT_SUPPORTED;
    if (attachment_profile && format == VK_FORMAT_D32_SFLOAT_S8_UINT &&
        (usage & (depth | transfer_destination)) == (depth | transfer_destination))
        return VK_ERROR_FORMAT_NOT_SUPPORTED;
    if (attachment_profile && format == VK_FORMAT_D32_SFLOAT_S8_UINT && (usage & depth) != 0) {
        // Answered here, not by the driver, because D32_SFLOAT_S8_UINT support is optional in Vulkan.
        result->maxExtent = {16384, 16384, 1};
        result->maxMipLevels = 15;
        result->maxArrayLayers = 2048;
        result->sampleCounts = khaoz::gpu::abi_u32(VK_SAMPLE_COUNT_1_BIT);
        result->maxResourceSize = uint64_t{1} << 31u;
        return VK_SUCCESS;
    }
    if (attachment_profile && (usage & sampled) != 0 &&
        ((format == VK_FORMAT_B8G8R8A8_UNORM && (usage & color) != 0) ||
         (format == VK_FORMAT_D32_SFLOAT && (usage & depth) != 0)))
        return VK_ERROR_FORMAT_NOT_SUPPORTED;
    if (advertise_four_samples &&
        (((format == VK_FORMAT_R8G8B8A8_UNORM || format == VK_FORMAT_R32_SFLOAT) && (usage & color) != 0) ||
         (format == VK_FORMAT_D32_SFLOAT_S8_UINT && (usage & depth) != 0))) {
        constexpr auto samples =
            khaoz::gpu::abi_u32(VK_SAMPLE_COUNT_1_BIT) | khaoz::gpu::abi_u32(VK_SAMPLE_COUNT_4_BIT);
        *result = {{2, 2, 1}, 2, 1, samples, 4096};
        return VK_SUCCESS;
    }
    const auto status = query(device, format, type, tiling, usage, flags, result);
    const auto transfer_chain = sampled | transfer_destination | khaoz::gpu::abi_u32(VK_IMAGE_USAGE_TRANSFER_SRC_BIT);
    if (status == VK_SUCCESS && deny_mip_transfer_chain && format == VK_FORMAT_R8G8B8A8_UNORM &&
        usage == transfer_chain)
        result->maxMipLevels = 1;
    if (status == VK_SUCCESS && attachment_profile && (usage & color) != 0)
        result->sampleCounts |= khaoz::gpu::abi_u32(VK_SAMPLE_COUNT_4_BIT);
    if (status == VK_SUCCESS && advertise_four_samples)
        result->sampleCounts |= khaoz::gpu::abi_u32(VK_SAMPLE_COUNT_4_BIT);
    return status;
}

void record_shader_modes(const VkShaderModuleCreateInfo& desc) {
    constexpr uint32_t op_entry_point = 15;
    constexpr uint32_t op_execution_mode = 16;
    constexpr uint32_t signed_zero_inf_nan_preserve = 4461;
    const std::span words{desc.pCode, desc.codeSize / sizeof(uint32_t)};
    constexpr uint32_t execution_model_vertex = 0;
    constexpr uint32_t execution_model_fragment = 4;
    constexpr uint32_t execution_model_compute = 5;
    uint32_t entry{};
    uint32_t stage{};
    for (size_t offset = 5; offset < words.size();) {
        const auto length = words[offset] >> 16u;
        if (length == 0 || length > words.size() - offset)
            return;
        const auto opcode = words[offset] & 0xffffu;
        if (opcode == op_entry_point && length >= 3) {
            const auto model = words[offset + 1];
            stage = 0;
            if (model == execution_model_vertex)
                stage = static_cast<uint32_t>(VK_SHADER_STAGE_VERTEX_BIT);
            else if (model == execution_model_fragment)
                stage = static_cast<uint32_t>(VK_SHADER_STAGE_FRAGMENT_BIT);
            else if (model == execution_model_compute) {
                stage = khaoz::gpu::abi_u32(VK_SHADER_STAGE_COMPUTE_BIT);
                compute_shader_words.assign(words.begin(), words.end());
            }
            entry = words[offset + 2];
            shader_modes_seen.observed |= stage;
        }
        if (opcode == op_execution_mode && length == 4 && words[offset + 1] == entry &&
            words[offset + 2] == signed_zero_inf_nan_preserve && words[offset + 3] == 32)
            shader_modes_seen.precise |= stage;
        offset += length;
    }
}

VKAPI_ATTR VkResult VKAPI_CALL create_shader(VkDevice device, const VkShaderModuleCreateInfo* desc,
                                             const VkAllocationCallbacks* allocator, VkShaderModule* result) {
    {
        std::unique_lock lock(control);
        if (hold_shader_creation) {
            shader_creation_entered = true;
            changed.notify_all();
            changed.wait(lock, [] { return !hold_shader_creation; });
        }
        if (std::exchange(fail_shader_creation, false))
            return VK_ERROR_OUT_OF_HOST_MEMORY;
        if (observe_shader_modes)
            record_shader_modes(*desc);
    }
    return find<PFN_vkCreateShaderModule>(device, "vkCreateShaderModule")(device, desc, allocator, result);
}

VKAPI_ATTR VkResult VKAPI_CALL allocate_descriptors(VkDevice device, const VkDescriptorSetAllocateInfo* desc,
                                                    VkDescriptorSet* sets) {
    {
        std::unique_lock lock(control);
        if (descriptor_creations.refuse())
            return VK_ERROR_OUT_OF_DEVICE_MEMORY;
        if (hold_descriptor_allocation) {
            descriptor_allocation_entered = true;
            changed.notify_all();
            changed.wait(lock, [] { return !hold_descriptor_allocation; });
        }
    }
    const auto status = find<PFN_vkAllocateDescriptorSets>(device, "vkAllocateDescriptorSets")(device, desc, sets);
    if (status == VK_SUCCESS) {
        std::lock_guard lock(control);
        live_objects.descriptor_sets += desc->descriptorSetCount;
        releases.allocate({sets, desc->descriptorSetCount});
    }
    return status;
}

VKAPI_ATTR VkResult VKAPI_CALL free_descriptors(VkDevice device, VkDescriptorPool pool, uint32_t count,
                                                const VkDescriptorSet* sets) {
    {
        std::lock_guard lock(control);
        if (std::exchange(fail_descriptor_free, false))
            return VK_ERROR_OUT_OF_HOST_MEMORY;
        for (const auto set : std::span{sets, count})
            require_completed(device, set);
        if (material_samplers)
            material_samplers->release({sets, count});
        live_objects.descriptor_sets -= count;
    }
    return find<PFN_vkFreeDescriptorSets>(device, "vkFreeDescriptorSets")(device, pool, count, sets);
}

VKAPI_ATTR VkResult VKAPI_CALL device_extensions(VkPhysicalDevice device, const char* layer, uint32_t* count,
                                                 VkExtensionProperties* entries) {
    const auto query = trampoline<PFN_vkEnumerateDeviceExtensionProperties>("vkEnumerateDeviceExtensionProperties");
    if (layer != nullptr)
        return portability.extensions(query, device, layer, count, entries);
    return executables.extensions(count, entries, [&](uint32_t* length, VkExtensionProperties* data) {
        return portability.extensions(query, device, nullptr, length, data);
    });
}

VKAPI_ATTR VkResult VKAPI_CALL create_device(VkPhysicalDevice physical, const VkDeviceCreateInfo* desc,
                                             const VkAllocationCallbacks* allocator, VkDevice* result) {
    {
        std::lock_guard lock(control);
        if (std::exchange(fail_device_creation, false))
            return VK_ERROR_INITIALIZATION_FAILED;
    }
    device_state state{};
    size_t queue_capacity{};
    for (const auto& queue : std::span{desc->pQueueCreateInfos, desc->queueCreateInfoCount})
        queue_capacity += queue.queueCount;
    try {
        state.queues.reserve(queue_capacity);
    } catch (const std::bad_alloc&) {
        return VK_ERROR_OUT_OF_HOST_MEMORY;
    }
    const auto create = trampoline<PFN_vkCreateDevice>("vkCreateDevice");
    const auto status = executables.create_device(*desc, [&](const auto* adjusted) {
        return portability.create_device(create, physical, adjusted, allocator, result);
    });
    if (status == VK_SUCCESS) {
        state.device = *result;
        try {
            std::lock_guard lock(control);
            const auto owner = std::ranges::find_if(live_instances, [physical](const instance_state& entry) {
                return std::ranges::find(entry.physical_devices, physical) != entry.physical_devices.end();
            });
            if (owner != live_instances.end())
                state.instance = owner->instance;
            live_devices.push_back(std::move(state));
        } catch (const std::bad_alloc&) {
            find<PFN_vkDestroyDevice>(*result, "vkDestroyDevice")(*result, allocator);
            *result = VK_NULL_HANDLE;
            return VK_ERROR_OUT_OF_HOST_MEMORY;
        }
    }
    return status;
}

VKAPI_ATTR VkResult VKAPI_CALL fail_version(uint32_t*) { return VK_ERROR_INITIALIZATION_FAILED; }

VKAPI_ATTR VkResult VKAPI_CALL supported_version(uint32_t* version) {
    *version = VK_API_VERSION_1_3;
    return VK_SUCCESS;
}

VKAPI_ATTR VkResult VKAPI_CALL old_version(uint32_t* version) {
    *version = VK_API_VERSION_1_2;
    return VK_SUCCESS;
}

VKAPI_ATTR VkResult VKAPI_CALL create_instance(const VkInstanceCreateInfo* desc, const VkAllocationCallbacks* allocator,
                                               VkInstance* result) {
    {
        std::lock_guard lock(control);
        image_creations.until_failure = 0;
        image_creations.fails_twice = false;
        buffer_creations.until_failure = 0;
        buffer_creations.fails_twice = false;
        descriptor_creations.until_failure = 0;
        pipeline_creations.until_failure = 0;
        sampler_creations.until_failure = 0;
        submission_requests.until_failure = 0;
        if (std::exchange(fail_instance_creation, false))
            return VK_ERROR_INITIALIZATION_FAILED;
    }
    reject_adapters = std::exchange(reject_next_adapters, false);
    limit_adapter_version = std::exchange(limit_next_adapter_version, false);
    disable_float_controls = std::exchange(disable_next_float_controls, false);
    limit_pipeline_descriptors = std::exchange(limit_next_pipeline_descriptors, false);
    active_compute_limit = std::exchange(next_compute_limit, compute_limit::none);
    disable_bgra8_blending = std::exchange(disable_next_bgra8_blending, false);
    attachment_profile = std::exchange(next_attachment_profile, false);
    limit_color_attachments = std::exchange(limit_next_color_attachments, false);
    limit_fragment_storage = std::exchange(limit_next_fragment_storage, false);
    disable_timestamps = std::exchange(disable_next_timestamps, false);
    denied_mipmap_feature = std::exchange(next_denied_mipmap_feature, VkFormatFeatureFlags{0});
    deny_mip_transfer_chain = std::exchange(deny_next_mip_transfer_chain, false);
    deny_sampled_storage_combination = std::exchange(deny_next_sampled_storage_combination, false);
    deny_cube_arrays = std::exchange(deny_next_cube_arrays, false);
    advertise_four_samples = std::exchange(advertise_next_four_samples, false);
    portability.begin_instance();
    executables.begin_instance();
    if (std::exchange(require_validation_off, false) && desc->enabledLayerCount != 0)
        return VK_ERROR_INITIALIZATION_FAILED;
    if (std::exchange(require_sync_validation, false)) {
        bool enabled = false;
        for (auto* entry = static_cast<const VkBaseInStructure*>(desc->pNext); entry != nullptr; entry = entry->pNext) {
            if (entry->sType != VK_STRUCTURE_TYPE_VALIDATION_FEATURES_EXT)
                continue;
            // Vulkan pNext headers identify the concrete structure before it is accessed.
            // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
            const auto& validation = *reinterpret_cast<const VkValidationFeaturesEXT*>(entry);
            for (uint32_t i = 0; i < validation.enabledValidationFeatureCount; ++i)
                enabled |= validation.pEnabledValidationFeatures[i] ==
                           VK_VALIDATION_FEATURE_ENABLE_SYNCHRONIZATION_VALIDATION_EXT;
        }
        if (!enabled)
            return VK_ERROR_INITIALIZATION_FAILED;
    }
    const auto create = find_instance<PFN_vkCreateInstance>(VK_NULL_HANDLE, "vkCreateInstance");
    const auto status = create(desc, allocator, result);
    if (status == VK_SUCCESS) {
        try {
            std::lock_guard lock(control);
            live_instances.push_back({*result, {}});
        } catch (const std::bad_alloc&) {
            find_instance<PFN_vkDestroyInstance>(*result, "vkDestroyInstance")(*result, allocator);
            *result = VK_NULL_HANDLE;
            return VK_ERROR_OUT_OF_HOST_MEMORY;
        }
    }
    return status;
}

VKAPI_ATTR void VKAPI_CALL destroy_instance(VkInstance instance, const VkAllocationCallbacks* allocator) {
    if (instance != VK_NULL_HANDLE) {
        std::lock_guard lock(control);
        std::erase_if(live_instances, [instance](const instance_state& entry) { return entry.instance == instance; });
    }
    trampoline<PFN_vkDestroyInstance>("vkDestroyInstance")(instance, allocator);
}

bool refuse_creation(creation_kind& kind) {
    std::lock_guard lock(control);
    return kind.refuse();
}

VKAPI_ATTR VkResult VKAPI_CALL create_pipeline_cache(VkDevice device, const VkPipelineCacheCreateInfo* desc,
                                                     const VkAllocationCallbacks* allocator, VkPipelineCache* cache) {
    {
        const std::lock_guard lock(control);
        if (desc->initialDataSize != 0 && std::exchange(refuse_cache_seed, false))
            return VK_ERROR_INITIALIZATION_FAILED;
    }
    return find<PFN_vkCreatePipelineCache>(device, "vkCreatePipelineCache")(device, desc, allocator, cache);
}

VKAPI_ATTR VkResult VKAPI_CALL create_graphics(VkDevice device, VkPipelineCache cache, uint32_t count,
                                               const VkGraphicsPipelineCreateInfo* infos,
                                               const VkAllocationCallbacks* allocator, VkPipeline* result) {
    if (refuse_creation(pipeline_creations))
        return VK_ERROR_OUT_OF_DEVICE_MEMORY;
    const auto status =
        executables.create_graphics(find<PFN_vkCreateGraphicsPipelines>(device, "vkCreateGraphicsPipelines"), device,
                                    cache, {infos, count}, allocator, result);
    if (status != VK_SUCCESS || count == 0)
        return status;
    std::lock_guard lock(control);
    graphics_cache = cache;
    last_pipeline = {std::bit_cast<uint64_t>(infos->layout), 0, 0, 0, 0};
    for (auto* entry = static_cast<const VkBaseInStructure*>(infos->pNext); entry != nullptr; entry = entry->pNext) {
        if (entry->sType != VK_STRUCTURE_TYPE_PIPELINE_RENDERING_CREATE_INFO)
            continue;
        // Vulkan identifies the concrete pNext structure through its type field.
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
        const auto& rendering = *reinterpret_cast<const VkPipelineRenderingCreateInfo*>(entry);
        last_pipeline.dynamic_rendering = infos->renderPass == VK_NULL_HANDLE ? 1u : 0u;
        if (rendering.colorAttachmentCount != 0)
            last_pipeline.color_format = khaoz::gpu::abi_u32(rendering.pColorAttachmentFormats[0]);
        last_pipeline.depth_format = khaoz::gpu::abi_u32(rendering.depthAttachmentFormat);
        last_pipeline.stencil_format = khaoz::gpu::abi_u32(rendering.stencilAttachmentFormat);
        break;
    }
    return status;
}

VKAPI_ATTR VkResult VKAPI_CALL create_compute(VkDevice device, VkPipelineCache cache, uint32_t count,
                                              const VkComputePipelineCreateInfo* infos,
                                              const VkAllocationCallbacks* allocator, VkPipeline* result) {
    if (refuse_creation(pipeline_creations))
        return VK_ERROR_OUT_OF_DEVICE_MEMORY;
    {
        const std::lock_guard lock(control);
        compute_cache = cache;
    }
    return find<PFN_vkCreateComputePipelines>(device, "vkCreateComputePipelines")(device, cache, count, infos,
                                                                                  allocator, result);
}

VKAPI_ATTR void VKAPI_CALL begin_rendering(VkCommandBuffer command, const VkRenderingInfo* rendering) {
    {
        std::lock_guard lock(control);
        recorded_commands.count();
        ++begun_renderings;
        mipmaps.begin_rendering(command);
        timestamps.begin_rendering(command, *rendering);
        releases.attach(command, *rendering);
        last_depth_rendering = {};
        if (const auto* depth = rendering->pDepthAttachment; depth != nullptr) {
            last_depth_view = depth->imageView;
            last_depth_rendering.attachment_live = last_depth_view != VK_NULL_HANDLE;
            last_depth_rendering.clear_depth = depth->clearValue.depthStencil.depth;
            last_depth_rendering.depth_layout = khaoz::gpu::abi_u32(depth->imageLayout);
            last_depth_rendering.depth_load = khaoz::gpu::abi_u32(depth->loadOp);
            last_depth_rendering.depth_store = khaoz::gpu::abi_u32(depth->storeOp);
        }
        if (const auto* stencil = rendering->pStencilAttachment; stencil != nullptr) {
            last_depth_rendering.clear_stencil = stencil->clearValue.depthStencil.stencil;
            last_depth_rendering.stencil_layout = khaoz::gpu::abi_u32(stencil->imageLayout);
            last_depth_rendering.stencil_load = khaoz::gpu::abi_u32(stencil->loadOp);
            last_depth_rendering.stencil_store = khaoz::gpu::abi_u32(stencil->storeOp);
        }
    }
    trampoline<PFN_vkCmdBeginRendering>("vkCmdBeginRendering")(command, rendering);
}

VKAPI_ATTR void VKAPI_CALL end_rendering(VkCommandBuffer command) {
    {
        std::lock_guard lock(control);
        recorded_commands.count();
        mipmaps.end_rendering(command);
        timestamps.end_rendering(command);
    }
    trampoline<PFN_vkCmdEndRendering>("vkCmdEndRendering")(command);
}

VKAPI_ATTR void VKAPI_CALL blit_image(VkCommandBuffer command, VkImage source, VkImageLayout read, VkImage target,
                                      VkImageLayout write, uint32_t count, const VkImageBlit* regions,
                                      VkFilter filter) {
    {
        std::lock_guard lock(control);
        if (!recorded_commands.forwards_transfer())
            return;
        releases.use(command, source, target);
        if (source == target)
            mipmaps.blit(command, source, std::span(regions, count));
    }
    trampoline<PFN_vkCmdBlitImage>("vkCmdBlitImage")(command, source, read, target, write, count, regions, filter);
}

VKAPI_ATTR VkResult VKAPI_CALL create_image_view(VkDevice device, const VkImageViewCreateInfo* desc,
                                                 const VkAllocationCallbacks* allocator, VkImageView* out) {
    const auto status = find<PFN_vkCreateImageView>(device, "vkCreateImageView")(device, desc, allocator, out);
    std::lock_guard lock(control);
    if (status == VK_SUCCESS) {
        mipmaps.created(*desc, *out);
        releases.view(*out, desc->image);
    }
    return status;
}

VKAPI_ATTR void VKAPI_CALL destroy_image_view(VkDevice device, VkImageView view,
                                              const VkAllocationCallbacks* allocator) {
    find<PFN_vkDestroyImageView>(device, "vkDestroyImageView")(device, view, allocator);
    std::lock_guard lock(control);
    mipmaps.destroyed(view);
    releases.destroy_view(view);
    if (view == last_depth_view) {
        last_depth_rendering.attachment_live = false;
        last_depth_view = VK_NULL_HANDLE;
    }
}

gpu_fixture_attachment_initialization initialization_range(const VkImageSubresourceRange& range) {
    return {.color = {},
            .depth = 0,
            .stencil = 0,
            .aspects = range.aspectMask,
            .base_mip = range.baseMipLevel,
            .mip_count = range.levelCount,
            .base_layer = range.baseArrayLayer,
            .layer_count = range.layerCount};
}

VKAPI_ATTR void VKAPI_CALL clear_depth_image(VkCommandBuffer command, VkImage image, VkImageLayout layout,
                                             const VkClearDepthStencilValue* clear, uint32_t count,
                                             const VkImageSubresourceRange* ranges) {
    if (count != 0) {
        std::lock_guard lock(control);
        releases.use(command, image);
        last_attachment_initialization = initialization_range(ranges[0]);
        last_attachment_initialization.depth = clear->depth;
        last_attachment_initialization.stencil = clear->stencil;
    }
    trampoline<PFN_vkCmdClearDepthStencilImage>("vkCmdClearDepthStencilImage")(command, image, layout, clear, count,
                                                                               ranges);
}

VKAPI_ATTR void VKAPI_CALL clear_color_image(VkCommandBuffer command, VkImage image, VkImageLayout layout,
                                             const VkClearColorValue* clear, uint32_t count,
                                             const VkImageSubresourceRange* ranges) {
    if (count != 0) {
        std::lock_guard lock(control);
        releases.use(command, image);
        last_attachment_initialization = initialization_range(ranges[0]);
        std::ranges::copy(std::span(clear->float32), last_attachment_initialization.color.begin());
        setup_texture.clear(command, image);
    }
    trampoline<PFN_vkCmdClearColorImage>("vkCmdClearColorImage")(command, image, layout, clear, count, ranges);
}

VKAPI_ATTR void VKAPI_CALL copy_buffer_to_image(VkCommandBuffer command, VkBuffer source, VkImage image,
                                                VkImageLayout layout, uint32_t count,
                                                const VkBufferImageCopy* regions) {
    {
        std::lock_guard lock(control);
        if (!recorded_commands.forwards_transfer())
            return;
        releases.use(command, source, image);
        if (count != 0)
            setup_texture.upload(command, image);
        if (observe_image_uploads && count != 0)
            uploaded_images.insert(image);
    }
    trampoline<PFN_vkCmdCopyBufferToImage>("vkCmdCopyBufferToImage")(command, source, image, layout, count, regions);
}

VKAPI_ATTR void VKAPI_CALL destroy_image(VkDevice device, VkImage image, const VkAllocationCallbacks* allocator) {
    {
        const std::lock_guard lock(control);
        require_completed(device, image);
    }
    find<PFN_vkDestroyImage>(device, "vkDestroyImage")(device, image, allocator);
    std::lock_guard lock(control);
    setup_texture.destroy(image);
    uploaded_images.erase(image);
    if (image != VK_NULL_HANDLE)
        --live_objects.images;
}

VKAPI_ATTR void VKAPI_CALL pipeline_barrier(VkCommandBuffer command, const VkDependencyInfo* dependency) {
    {
        std::lock_guard lock(control);
        if (!recorded_commands.forwards_barrier())
            return;
        releases.order(command, *dependency);
        if (dependency->imageMemoryBarrierCount != 0) {
            mipmaps.observe(command, std::span(dependency->pImageMemoryBarriers, dependency->imageMemoryBarrierCount));
            timestamps.barriers(command, {dependency->pImageMemoryBarriers, dependency->imageMemoryBarrierCount});
        }
        if (write_observer.armed && dependency->bufferMemoryBarrierCount + dependency->memoryBarrierCount != 0) {
            const std::span barriers(dependency->pBufferMemoryBarriers, dependency->bufferMemoryBarrierCount);
            const std::span memory(dependency->pMemoryBarriers, dependency->memoryBarrierCount);
            write_observer.command = command;
            write_observer.barriers.assign(barriers.begin(), barriers.end());
            write_observer.memory_barriers.assign(memory.begin(), memory.end());
        }
        readback.ordered(command, std::span(dependency->pBufferMemoryBarriers, dependency->bufferMemoryBarrierCount));
        readback.ordered(command, std::span(dependency->pMemoryBarriers, dependency->memoryBarrierCount));
    }
    trampoline<PFN_vkCmdPipelineBarrier2>("vkCmdPipelineBarrier2")(command, dependency);
}

template <class Barrier> bool orders_copy_after(const Barrier& barrier, buffer_read read) {
    auto read_stages = VK_PIPELINE_STAGE_2_ALL_GRAPHICS_BIT | VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT;
    auto read_access = VK_ACCESS_2_MEMORY_READ_BIT;
    switch (read) {
    case buffer_read::uniform:
        read_stages |= VK_PIPELINE_STAGE_2_FRAGMENT_SHADER_BIT;
        read_access |= VK_ACCESS_2_UNIFORM_READ_BIT;
        break;
    case buffer_read::vertex:
        read_stages |= VK_PIPELINE_STAGE_2_VERTEX_INPUT_BIT | VK_PIPELINE_STAGE_2_VERTEX_ATTRIBUTE_INPUT_BIT;
        read_access |= VK_ACCESS_2_VERTEX_ATTRIBUTE_READ_BIT;
        break;
    case buffer_read::index:
        read_stages |= VK_PIPELINE_STAGE_2_VERTEX_INPUT_BIT | VK_PIPELINE_STAGE_2_INDEX_INPUT_BIT;
        read_access |= VK_ACCESS_2_INDEX_READ_BIT;
        break;
    }
    constexpr auto copy_stages =
        VK_PIPELINE_STAGE_2_COPY_BIT | VK_PIPELINE_STAGE_2_ALL_TRANSFER_BIT | VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT;
    constexpr auto transfer_writes = VK_ACCESS_2_TRANSFER_WRITE_BIT | VK_ACCESS_2_MEMORY_WRITE_BIT;
    return (barrier.srcStageMask & read_stages) != 0 && (barrier.srcAccessMask & read_access) != 0 &&
           (barrier.dstStageMask & copy_stages) != 0 && (barrier.dstAccessMask & transfer_writes) != 0;
}

bool orders_buffer_copy(const VkBufferMemoryBarrier2& barrier, VkBuffer target, const VkBufferCopy& write,
                        buffer_read read) {
    return barrier.buffer == target && barrier.offset == write.dstOffset && barrier.size == write.size &&
           barrier.srcQueueFamilyIndex == barrier.dstQueueFamilyIndex && orders_copy_after(barrier, read);
}

// Vulkan fixes the source and destination parameter types for this entry.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
VKAPI_ATTR void VKAPI_CALL copy_buffer(VkCommandBuffer command, VkBuffer source, VkBuffer target, uint32_t count,
                                       const VkBufferCopy* regions) {
    {
        std::lock_guard lock(control);
        if (!recorded_commands.forwards_transfer())
            return;
        if (count != 0)
            readback.copied(command, target);
        releases.use(command, source, target);
        if (count != 0) {
            transfer_source.observe(source);
            upload.copied({.staging = source, .target = target});
            upload_target.observe(target);
        }
        if (write_observer.armed && count != 0) {
            const auto& write = regions[0];
            const auto read = write_observer.read;
            const bool ordered = command == write_observer.command &&
                                 (std::ranges::any_of(write_observer.barriers,
                                                      [&](const auto& barrier) {
                                                          return orders_buffer_copy(barrier, target, write, read);
                                                      }) ||
                                  std::ranges::any_of(write_observer.memory_barriers, [&](const auto& barrier) {
                                      return orders_copy_after(barrier, read);
                                  }));
            write_observer.result = {write.dstOffset, write.size, ordered};
            write_observer.armed = false;
        }
    }
    trampoline<PFN_vkCmdCopyBuffer>("vkCmdCopyBuffer")(command, source, target, count, regions);
}

enum class witnessed : uint8_t {
    copy_image,
    resolve_image,
    copy_image_to_buffer,
};

constexpr std::array witnessed_names{
    "vkCmdCopyImage",
    "vkCmdResolveImage",
    "vkCmdCopyImageToBuffer",
};

template <witnessed Command, class... Args> VKAPI_ATTR void VKAPI_CALL witnessed_command(Args... args) {
    {
        std::lock_guard lock(control);
        if (!recorded_commands.forwards_transfer())
            return;
        if constexpr (Command == witnessed::copy_image_to_buffer) {
            const auto copy = std::forward_as_tuple(args...);
            if (std::get<4>(copy) != 0)
                readback.copied(std::get<0>(copy), std::get<3>(copy));
        }
        releases.use(args...);
    }
    const auto* name = witnessed_names.at(static_cast<size_t>(Command));
    trampoline<void(VKAPI_PTR*)(Args...)>(name)(args...);
}

template <witnessed Command, class... Args> PFN_vkVoidFunction witness(void(VKAPI_PTR* /*signature*/)(Args...)) {
    return entry_point<PFN_vkVoidFunction>(&witnessed_command<Command, Args...>);
}

enum class counted : uint8_t {
    draw,
    set_viewport,
    set_scissor,
};

constexpr std::array counted_names{
    "vkCmdDraw",
    "vkCmdSetViewport",
    "vkCmdSetScissor",
};

void count_recorded_command() {
    std::lock_guard lock(control);
    recorded_commands.count();
}

template <counted Command, class... Args> VKAPI_ATTR void VKAPI_CALL counted_command(Args... args) {
    count_recorded_command();
    const auto* name = counted_names.at(static_cast<size_t>(Command));
    trampoline<void(VKAPI_PTR*)(Args...)>(name)(args...);
}

template <counted Command, class... Args> PFN_vkVoidFunction count(void(VKAPI_PTR* /*signature*/)(Args...)) {
    return entry_point<PFN_vkVoidFunction>(&counted_command<Command, Args...>);
}

PFN_vkVoidFunction count_draw_state(std::string_view symbol) {
    if (symbol == "vkCmdDraw")
        return count<counted::draw>(PFN_vkCmdDraw{});
    if (symbol == "vkCmdSetViewport")
        return count<counted::set_viewport>(PFN_vkCmdSetViewport{});
    if (symbol == "vkCmdSetScissor")
        return count<counted::set_scissor>(PFN_vkCmdSetScissor{});
    return nullptr;
}

PFN_vkVoidFunction witness_transfer(std::string_view symbol) {
    if (symbol == "vkCmdCopyImage")
        return witness<witnessed::copy_image>(PFN_vkCmdCopyImage{});
    if (symbol == "vkCmdResolveImage")
        return witness<witnessed::resolve_image>(PFN_vkCmdResolveImage{});
    if (symbol == "vkCmdCopyImageToBuffer")
        return witness<witnessed::copy_image_to_buffer>(PFN_vkCmdCopyImageToBuffer{});
    return nullptr;
}

// Vulkan fixes the adjacent first-binding and binding-count types.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
VKAPI_ATTR void VKAPI_CALL bind_vertex_buffers(VkCommandBuffer command, uint32_t first, uint32_t count,
                                               const VkBuffer* buffers, const VkDeviceSize* offsets) {
    {
        std::lock_guard lock(control);
        recorded_commands.count();
        for (const auto buffer : std::span{buffers, count})
            releases.use(command, buffer);
        if (geometry_observer.armed && first == 0 && count != 0) {
            geometry_observer.vertex = buffers[0];
            geometry_observer.lifetime.vertex_live = true;
        }
    }
    trampoline<PFN_vkCmdBindVertexBuffers>("vkCmdBindVertexBuffers")(command, first, count, buffers, offsets);
}

VKAPI_ATTR void VKAPI_CALL bind_index_buffer(VkCommandBuffer command, VkBuffer buffer, VkDeviceSize offset,
                                             VkIndexType format) {
    {
        std::lock_guard lock(control);
        recorded_commands.count();
        releases.use(command, buffer);
        if (geometry_observer.armed) {
            geometry_observer.index = buffer;
            geometry_observer.lifetime.index_live = true;
            geometry_observer.armed = false;
        }
    }
    trampoline<PFN_vkCmdBindIndexBuffer>("vkCmdBindIndexBuffer")(command, buffer, offset, format);
}

VKAPI_ATTR VkResult VKAPI_CALL map_memory(VkDevice device, VkDeviceMemory memory, VkDeviceSize offset,
                                          VkDeviceSize size, VkMemoryMapFlags flags, void** data) {
    staging_map_pause.park();
    return find<PFN_vkMapMemory>(device, "vkMapMemory")(device, memory, offset, size, flags, data);
}

VKAPI_ATTR VkResult VKAPI_CALL invalidate_memory(VkDevice device, uint32_t count, const VkMappedMemoryRange* ranges) {
    {
        std::lock_guard lock(control);
        invalidated_ranges += count;
    }
    return find<PFN_vkInvalidateMappedMemoryRanges>(device, "vkInvalidateMappedMemoryRanges")(device, count, ranges);
}

VKAPI_ATTR void VKAPI_CALL destroy_buffer(VkDevice device, VkBuffer buffer, const VkAllocationCallbacks* allocator) {
    staging_destroy_pause.park();
    {
        std::unique_lock lock(control);
        if (std::this_thread::get_id() == teardown_thread && !retirement_entered) {
            retirement_entered = true;
            // The upload block stays with the device, which destroys it during teardown.
            upload.state.released_before_retirement =
                upload.state.pool_destroys == 1 && upload.state.target_destroys == 1;
            changed.notify_all();
            changed.wait(lock, [] { return permit_retirement; });
        }
        if (hold_buffer_destroy && !buffer_destroy_entered) {
            buffer_destroy_entered = true;
            changed.notify_all();
            changed.wait(lock, [] { return !hold_buffer_destroy; });
        }
        require_completed(device, buffer);
        if (buffer == geometry_observer.vertex)
            geometry_observer.lifetime.vertex_live = false;
        if (buffer == geometry_observer.index)
            geometry_observer.lifetime.index_live = false;
    }
    find<PFN_vkDestroyBuffer>(device, "vkDestroyBuffer")(device, buffer, allocator);
    std::lock_guard lock(control);
    transfer_source.destroy(buffer);
    upload_target.destroy(buffer);
    upload.destroy_buffer(buffer);
    if (buffer != VK_NULL_HANDLE)
        --live_buffers;
}

VKAPI_ATTR VkResult VKAPI_CALL create_command_pool(VkDevice device, const VkCommandPoolCreateInfo* desc,
                                                   const VkAllocationCallbacks* allocator, VkCommandPool* pool) {
    {
        const std::lock_guard lock(control);
        if (std::exchange(lose_command_pool, false))
            return lose_device(device);
    }
    const auto result = find<PFN_vkCreateCommandPool>(device, "vkCreateCommandPool")(device, desc, allocator, pool);
    if (result == VK_SUCCESS) {
        std::lock_guard lock(control);
        upload.allocated(*pool);
    }
    return result;
}

VKAPI_ATTR void VKAPI_CALL destroy_command_pool(VkDevice device, VkCommandPool pool,
                                                const VkAllocationCallbacks* allocator) {
    {
        const std::lock_guard lock(control);
        require_completed(device, pool);
        releases.forget_pool(pool);
    }
    find<PFN_vkDestroyCommandPool>(device, "vkDestroyCommandPool")(device, pool, allocator);
    std::lock_guard lock(control);
    upload.destroy_pool(pool);
}

VKAPI_ATTR VkResult VKAPI_CALL allocate_commands(VkDevice device, const VkCommandBufferAllocateInfo* desc,
                                                 VkCommandBuffer* commands) {
    const auto status = find<PFN_vkAllocateCommandBuffers>(device, "vkAllocateCommandBuffers")(device, desc, commands);
    if (status == VK_SUCCESS) {
        const std::lock_guard lock(control);
        releases.allocate_commands(desc->commandPool, {commands, desc->commandBufferCount});
    }
    return status;
}

VKAPI_ATTR void VKAPI_CALL free_commands(VkDevice device, VkCommandPool pool, uint32_t count,
                                         const VkCommandBuffer* commands) {
    {
        const std::lock_guard lock(control);
        for (const auto command : std::span{commands, count}) {
            require_completed(device, command);
            releases.forget_command(command);
        }
    }
    find<PFN_vkFreeCommandBuffers>(device, "vkFreeCommandBuffers")(device, pool, count, commands);
}

void require_fixture_device(VkDevice device, const char* name) {
    if (device != VK_NULL_HANDLE)
        return;
    std::fprintf(stderr, "The Vulkan fixture rejects vkGetDeviceProcAddr with a null device for %s.\n", name);
    std::abort();
}

VKAPI_ATTR VkResult VKAPI_CALL create_sampler(VkDevice device, const VkSamplerCreateInfo* desc,
                                              const VkAllocationCallbacks* allocator, VkSampler* result) {
    if (refuse_creation(sampler_creations))
        return VK_ERROR_OUT_OF_DEVICE_MEMORY;
    const auto forwarded = portability.observe_sampler(*desc);
    const auto status = find<PFN_vkCreateSampler>(device, "vkCreateSampler")(device, &forwarded, allocator, result);
    if (status == VK_SUCCESS) {
        std::lock_guard lock(control);
        ++live_samplers;
        if (material_samplers)
            material_samplers->created(*result, forwarded);
    }
    return status;
}

VKAPI_ATTR void VKAPI_CALL destroy_sampler(VkDevice device, VkSampler sampler, const VkAllocationCallbacks* allocator) {
    find<PFN_vkDestroySampler>(device, "vkDestroySampler")(device, sampler, allocator);
    if (sampler == VK_NULL_HANDLE)
        return;
    std::lock_guard lock(control);
    --live_samplers;
}

VKAPI_ATTR void VKAPI_CALL update_descriptors(VkDevice device, uint32_t count, const VkWriteDescriptorSet* writes,
                                              uint32_t copy_count, const VkCopyDescriptorSet* copies) {
    {
        std::lock_guard lock(control);
        releases.describe({writes, count});
        if (material_samplers)
            material_samplers->update({writes, count});
    }
    find<PFN_vkUpdateDescriptorSets>(device, "vkUpdateDescriptorSets")(device, count, writes, copy_count, copies);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Vulkan fixes the set and dynamic offset arguments.
VKAPI_ATTR void VKAPI_CALL bind_descriptors(VkCommandBuffer command, VkPipelineBindPoint point, VkPipelineLayout layout,
                                            uint32_t first, uint32_t count, const VkDescriptorSet* sets,
                                            uint32_t offset_count, const uint32_t* offsets) {
    {
        std::lock_guard lock(control);
        recorded_commands.count();
        releases.bind(command, {sets, count});
        if (material_samplers && point == VK_PIPELINE_BIND_POINT_GRAPHICS && first == 0 && count != 0)
            material_samplers->bind(command, sets[0]);
    }
    trampoline<PFN_vkCmdBindDescriptorSets>("vkCmdBindDescriptorSets")(command, point, layout, first, count, sets,
                                                                       offset_count, offsets);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Vulkan fixes the indexed draw arguments.
VKAPI_ATTR void VKAPI_CALL draw_indexed(VkCommandBuffer command, uint32_t indices, uint32_t instances,
                                        uint32_t first_index, int32_t vertex_offset, uint32_t first_instance) {
    {
        std::lock_guard lock(control);
        recorded_commands.count();
        if (material_samplers)
            material_samplers->draw(command, first_instance, instances);
    }
    trampoline<PFN_vkCmdDrawIndexed>("vkCmdDrawIndexed")(command, indices, instances, first_index, vertex_offset,
                                                         first_instance);
}

VKAPI_ATTR VkResult VKAPI_CALL executable_properties(VkDevice, const VkPipelineInfoKHR* info, uint32_t* count,
                                                     VkPipelineExecutablePropertiesKHR* output) {
    return executables.properties(info->pipeline, count, output);
}

VKAPI_ATTR VkResult VKAPI_CALL executable_statistics(VkDevice, const VkPipelineExecutableInfoKHR* info, uint32_t* count,
                                                     VkPipelineExecutableStatisticKHR* output) {
    return executables.statistics(*info, count, output);
}

VKAPI_ATTR void VKAPI_CALL write_timestamp(VkCommandBuffer command, VkPipelineStageFlags2 stage, VkQueryPool pool,
                                           uint32_t index) {
    {
        std::lock_guard lock(control);
        timestamps.timestamp(command, index);
    }
    trampoline<PFN_vkCmdWriteTimestamp2>("vkCmdWriteTimestamp2")(command, stage, pool, index);
}

VKAPI_ATTR VkResult VKAPI_CALL begin_recording(VkCommandBuffer command, const VkCommandBufferBeginInfo* desc) {
    {
        const std::lock_guard lock(control);
        releases.begin(command);
    }
    return trampoline<PFN_vkBeginCommandBuffer>("vkBeginCommandBuffer")(command, desc);
}

VKAPI_ATTR VkResult VKAPI_CALL seal_recording(VkCommandBuffer command) {
    setup_end_pause.park();
    {
        std::lock_guard lock(control);
        timestamps.seal(command);
    }
    return trampoline<PFN_vkEndCommandBuffer>("vkEndCommandBuffer")(command);
}

VKAPI_ATTR VkResult VKAPI_CALL query_results(VkDevice device, VkQueryPool pool, uint32_t first, uint32_t count,
                                             size_t size, void* data, VkDeviceSize stride, VkQueryResultFlags flags) {
    {
        std::lock_guard lock(control);
        if (std::exchange(lose_timestamp_read, false))
            return lose_device(device);
        if (!timestamps.host_queries_ready())
            return VK_NOT_READY;
    }
    return find<PFN_vkGetQueryPoolResults>(device, "vkGetQueryPoolResults")(device, pool, first, count, size, data,
                                                                            stride, flags);
}

VKAPI_ATTR VkResult VKAPI_CALL create_image(VkDevice device, const VkImageCreateInfo* desc,
                                            const VkAllocationCallbacks* allocation, VkImage* result) {
    if (refuse_creation(image_creations))
        return VK_ERROR_OUT_OF_DEVICE_MEMORY;
    const auto status = find<PFN_vkCreateImage>(device, "vkCreateImage")(device, desc, allocation, result);
    if (status == VK_SUCCESS) {
        std::lock_guard lock(control);
        ++live_objects.images;
    }
    return status;
}

VKAPI_ATTR VkResult VKAPI_CALL create_buffer(VkDevice device, const VkBufferCreateInfo* desc,
                                             const VkAllocationCallbacks* allocation, VkBuffer* result) {
    if (refuse_creation(buffer_creations))
        return VK_ERROR_OUT_OF_DEVICE_MEMORY;
    const auto status = find<PFN_vkCreateBuffer>(device, "vkCreateBuffer")(device, desc, allocation, result);
    if (status == VK_SUCCESS) {
        std::lock_guard lock(control);
        ++live_buffers;
    }
    return status;
}

void park_compute_recording() {
    std::unique_lock lock(control);
    if (hold_compute_recording) {
        compute_recording_entered = true;
        changed.notify_all();
        changed.wait(lock, [] { return !hold_compute_recording; });
    }
}

VKAPI_ATTR void VKAPI_CALL bind_pipeline(VkCommandBuffer command, VkPipelineBindPoint point, VkPipeline pipeline) {
    if (point == VK_PIPELINE_BIND_POINT_COMPUTE)
        park_compute_recording();
    count_recorded_command();
    trampoline<PFN_vkCmdBindPipeline>("vkCmdBindPipeline")(command, point, pipeline);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Vulkan fixes the dispatch parameter order.
VKAPI_ATTR void VKAPI_CALL dispatch_compute(VkCommandBuffer command, uint32_t x, uint32_t y, uint32_t z) {
    park_compute_recording();
    count_recorded_command();
    trampoline<PFN_vkCmdDispatch>("vkCmdDispatch")(command, x, y, z);
}

PFN_vkVoidFunction device_interception(std::string_view symbol) {
    if (symbol == "vkGetDeviceQueue")
        return entry_point<PFN_vkVoidFunction>(get_queue);
    if (symbol == "vkGetDeviceQueue2")
        return entry_point<PFN_vkVoidFunction>(get_queue2);
    if (symbol == "vkQueueSubmit")
        return entry_point<PFN_vkVoidFunction>(submit_legacy);
    if (symbol == "vkQueueSubmit2" || symbol == "vkQueueSubmit2KHR")
        return entry_point<PFN_vkVoidFunction>(submit);
    if (symbol == "vkCmdBindPipeline")
        return entry_point<PFN_vkVoidFunction>(bind_pipeline);
    if (symbol == "vkCmdDispatch")
        return entry_point<PFN_vkVoidFunction>(dispatch_compute);
    if (symbol == "vkCmdPipelineBarrier2")
        return entry_point<PFN_vkVoidFunction>(pipeline_barrier);
    if (symbol == "vkCmdWriteTimestamp2")
        return entry_point<PFN_vkVoidFunction>(write_timestamp);
    if (symbol == "vkBeginCommandBuffer")
        return entry_point<PFN_vkVoidFunction>(begin_recording);
    if (symbol == "vkEndCommandBuffer")
        return entry_point<PFN_vkVoidFunction>(seal_recording);
    if (symbol == "vkGetQueryPoolResults")
        return entry_point<PFN_vkVoidFunction>(query_results);
    if (symbol == "vkCmdCopyBuffer")
        return entry_point<PFN_vkVoidFunction>(copy_buffer);
    if (symbol == "vkCmdCopyBufferToImage")
        return entry_point<PFN_vkVoidFunction>(copy_buffer_to_image);
    if (const auto transfer = witness_transfer(symbol); transfer != nullptr)
        return transfer;
    if (const auto draw_state = count_draw_state(symbol); draw_state != nullptr)
        return draw_state;
    if (symbol == "vkCmdBindVertexBuffers")
        return entry_point<PFN_vkVoidFunction>(bind_vertex_buffers);
    if (symbol == "vkCmdBindIndexBuffer")
        return entry_point<PFN_vkVoidFunction>(bind_index_buffer);
    if (symbol == "vkCreateCommandPool")
        return entry_point<PFN_vkVoidFunction>(create_command_pool);
    if (symbol == "vkDestroyCommandPool")
        return entry_point<PFN_vkVoidFunction>(destroy_command_pool);
    if (symbol == "vkAllocateCommandBuffers")
        return entry_point<PFN_vkVoidFunction>(allocate_commands);
    if (symbol == "vkFreeCommandBuffers")
        return entry_point<PFN_vkVoidFunction>(free_commands);
    if (symbol == "vkMapMemory")
        return entry_point<PFN_vkVoidFunction>(map_memory);
    if (symbol == "vkInvalidateMappedMemoryRanges")
        return entry_point<PFN_vkVoidFunction>(invalidate_memory);
    if (symbol == "vkDestroyImage")
        return entry_point<PFN_vkVoidFunction>(destroy_image);
    if (symbol == "vkDestroyBuffer")
        return entry_point<PFN_vkVoidFunction>(destroy_buffer);
    if (symbol == "vkCreateImage")
        return entry_point<PFN_vkVoidFunction>(create_image);
    if (symbol == "vkCreateBuffer")
        return entry_point<PFN_vkVoidFunction>(create_buffer);
    if (symbol == "vkCreateImageView")
        return entry_point<PFN_vkVoidFunction>(create_image_view);
    if (symbol == "vkDestroyImageView")
        return entry_point<PFN_vkVoidFunction>(destroy_image_view);
    if (symbol == "vkCmdClearColorImage")
        return entry_point<PFN_vkVoidFunction>(clear_color_image);
    if (symbol == "vkCmdClearDepthStencilImage")
        return entry_point<PFN_vkVoidFunction>(clear_depth_image);
    if (symbol == "vkCmdBeginRendering")
        return entry_point<PFN_vkVoidFunction>(begin_rendering);
    if (symbol == "vkCmdEndRendering")
        return entry_point<PFN_vkVoidFunction>(end_rendering);
    if (symbol == "vkCmdBlitImage")
        return entry_point<PFN_vkVoidFunction>(blit_image);
    if (symbol == "vkWaitSemaphores")
        return entry_point<PFN_vkVoidFunction>(wait);
    if (symbol == "vkWaitForFences")
        return entry_point<PFN_vkVoidFunction>(wait_fences);
    if (symbol == "vkResetFences")
        return entry_point<PFN_vkVoidFunction>(reset_fences);
    if (symbol == "vkDestroyFence")
        return entry_point<PFN_vkVoidFunction>(destroy_fence);
    if (symbol == "vkGetSemaphoreCounterValue")
        return entry_point<PFN_vkVoidFunction>(counter);
    if (symbol == "vkDestroySampler")
        return entry_point<PFN_vkVoidFunction>(destroy_sampler);
    if (symbol == "vkCreateSampler")
        return entry_point<PFN_vkVoidFunction>(create_sampler);
    if (symbol == "vkCreateShaderModule")
        return entry_point<PFN_vkVoidFunction>(create_shader);
    if (symbol == "vkCreatePipelineCache")
        return entry_point<PFN_vkVoidFunction>(create_pipeline_cache);
    if (symbol == "vkCreateGraphicsPipelines")
        return entry_point<PFN_vkVoidFunction>(create_graphics);
    if (symbol == "vkCreateComputePipelines")
        return entry_point<PFN_vkVoidFunction>(create_compute);
    if (executables.enabled() && symbol == "vkGetPipelineExecutablePropertiesKHR")
        return entry_point<PFN_vkVoidFunction>(executable_properties);
    if (executables.enabled() && symbol == "vkGetPipelineExecutableStatisticsKHR")
        return entry_point<PFN_vkVoidFunction>(executable_statistics);
    if (symbol == "vkUpdateDescriptorSets")
        return entry_point<PFN_vkVoidFunction>(update_descriptors);
    if (symbol == "vkCmdBindDescriptorSets")
        return entry_point<PFN_vkVoidFunction>(bind_descriptors);
    if (symbol == "vkCmdDrawIndexed")
        return entry_point<PFN_vkVoidFunction>(draw_indexed);
    if (symbol == "vkAllocateDescriptorSets")
        return entry_point<PFN_vkVoidFunction>(allocate_descriptors);
    if (symbol == "vkFreeDescriptorSets")
        return entry_point<PFN_vkVoidFunction>(free_descriptors);
    if (symbol == "vkDeviceWaitIdle")
        return entry_point<PFN_vkVoidFunction>(idle);
    if (symbol == "vkQueueWaitIdle")
        return entry_point<PFN_vkVoidFunction>(idle_queue);
    if (symbol == "vkDestroyDevice")
        return entry_point<PFN_vkVoidFunction>(destroy);
    return nullptr;
}

bool driver_may_lack(std::string_view symbol) { return symbol == "vkGetDeviceQueue2" || symbol == "vkQueueSubmit2KHR"; }

PFN_vkVoidFunction live_device_dispatch(VkDevice device, const char* name) {
    if (const auto intercepted = device_interception(name); intercepted != nullptr) {
        if (!driver_may_lack(name) || system_driver().device(device, name) != nullptr)
            return intercepted;
        return nullptr;
    }
    return system_driver().device(device, name);
}

VKAPI_ATTR PFN_vkVoidFunction VKAPI_CALL device_dispatch(VkDevice device, const char* name) {
    std::lock_guard lock(control);
    if (device == VK_NULL_HANDLE && allow_null_device_lookups)
        return nullptr;
    require_fixture_device(device, name);
    return lookup_device(device) == live_devices.end() ? nullptr : live_device_dispatch(device, name);
}

VkInstance latest_instance() { return live_instances.empty() ? VK_NULL_HANDLE : live_instances.back().instance; }

VkResult wait_for_completion(VkDevice device, const submission_completion& completion) {
    VkSemaphoreWaitInfo wait_info{};
    wait_info.sType = VK_STRUCTURE_TYPE_SEMAPHORE_WAIT_INFO;
    wait_info.semaphoreCount = 1;
    wait_info.pSemaphores = &completion.semaphore;
    wait_info.pValues = &completion.value;
    return find<PFN_vkWaitSemaphores>(device, "vkWaitSemaphores")(device, &wait_info, UINT64_MAX);
}

} // namespace

extern "C" __attribute__((visibility("default"))) void gpu_fixture_control(gpu_fixture_command command) {
    std::unique_lock lock(control);
    switch (command) {
    case gpu_fixture_command::lose_next_submit:
        lose_submit = true;
        break;
    case gpu_fixture_command::lose_next_counter_read:
        lose_counter = true;
        break;
    case gpu_fixture_command::lose_next_command_pool:
        lose_command_pool = true;
        break;
    case gpu_fixture_command::fail_next_idle:
        fail_idle = true;
        break;
    case gpu_fixture_command::watch_teardown:
        teardown_thread = std::this_thread::get_id();
        retirement_entered = false;
        permit_retirement = false;
        break;
    case gpu_fixture_command::teardown_waiting:
        upload.state.teardown_waited = true;
        changed.notify_all();
        break;
    case gpu_fixture_command::await_wait_or_retirement:
        changed.wait(lock, [] { return upload.state.teardown_waited || retirement_entered; });
        break;
    case gpu_fixture_command::permit_retirement:
        permit_retirement = true;
        changed.notify_all();
        break;
    case gpu_fixture_command::hold_device_idle:
        hold_idle = true;
        idle_entered = false;
        break;
    case gpu_fixture_command::await_device_idle:
        changed.wait(lock, [] { return idle_entered; });
        break;
    case gpu_fixture_command::release_device_idle:
        hold_idle = false;
        changed.notify_all();
        break;
    case gpu_fixture_command::hold_blocking_wait:
        hold_wait = true;
        wait_entered = false;
        break;
    case gpu_fixture_command::await_blocking_wait:
        changed.wait(lock, [] { return wait_entered || !hold_wait; });
        break;
    case gpu_fixture_command::release_blocking_wait:
        hold_wait = false;
        changed.notify_all();
        break;
    case gpu_fixture_command::report_validation_error:
        report_validation_error(latest_instance());
        break;
    case gpu_fixture_command::no_devices:
        // What the Khronos loader answers when its drivers report no device.
        no_devices = VK_ERROR_INITIALIZATION_FAILED;
        break;
    case gpu_fixture_command::empty_device_list:
        no_devices = VK_SUCCESS;
        break;
    case gpu_fixture_command::reject_adapters:
        reject_next_adapters = true;
        break;
    case gpu_fixture_command::limit_adapter_version:
        limit_next_adapter_version = true;
        break;
    case gpu_fixture_command::require_sync_validation:
        require_sync_validation = true;
        break;
    case gpu_fixture_command::require_validation_off:
        require_validation_off = true;
        break;
    case gpu_fixture_command::hold_submit:
        hold_submit = true;
        submit_entered = false;
        break;
    case gpu_fixture_command::await_submit:
        changed.wait(lock, [] { return submit_entered; });
        break;
    case gpu_fixture_command::release_submit:
        hold_submit = false;
        changed.notify_all();
        break;
    case gpu_fixture_command::observe_upload:
        upload.arm(VK_SUCCESS);
        break;
    case gpu_fixture_command::reject_host_oom:
        upload.arm(VK_ERROR_OUT_OF_HOST_MEMORY);
        break;
    case gpu_fixture_command::reject_device_oom:
        upload.arm(VK_ERROR_OUT_OF_DEVICE_MEMORY);
        break;
    case gpu_fixture_command::update_returned:
        upload.finish_update();
        update_returned = true;
        changed.notify_all();
        break;
    case gpu_fixture_command::await_cleanup_or_return:
        changed.wait(lock, [] { return update_returned || buffer_destroy_entered; });
        break;
    case gpu_fixture_command::hold_buffer_destroy:
        update_returned = false;
        hold_buffer_destroy = true;
        buffer_destroy_entered = false;
        break;
    case gpu_fixture_command::await_buffer_destroy:
        changed.wait(lock, [] { return buffer_destroy_entered; });
        break;
    case gpu_fixture_command::release_buffer_destroy:
        hold_buffer_destroy = false;
        changed.notify_all();
        break;
    case gpu_fixture_command::report_during_submit:
        report_during_submit = true;
        break;
    case gpu_fixture_command::release_only_waited_submissions:
        release_only_waited_submissions = true;
        break;
    case gpu_fixture_command::disable_float_controls:
        disable_next_float_controls = true;
        break;
    case gpu_fixture_command::hold_shader_creation:
        hold_shader_creation = true;
        shader_creation_entered = false;
        break;
    case gpu_fixture_command::await_shader_creation:
        changed.wait(lock, [] { return shader_creation_entered || !hold_shader_creation; });
        break;
    case gpu_fixture_command::release_shader_creation:
        hold_shader_creation = false;
        changed.notify_all();
        break;
    case gpu_fixture_command::fail_instance_version:
        fail_instance_version = true;
        break;
    case gpu_fixture_command::omit_create_instance:
        report_supported_version = true;
        omit_create_instance = true;
        break;
    case gpu_fixture_command::omit_instance_extensions:
        report_supported_version = true;
        omit_instance_extensions = true;
        break;
    case gpu_fixture_command::omit_instance_layers:
        report_supported_version = true;
        omit_instance_layers = true;
        break;
    case gpu_fixture_command::fail_next_instance_creation:
        report_supported_version = true;
        fail_instance_creation = true;
        break;
    case gpu_fixture_command::limit_instance_version:
        limit_instance_version = true;
        break;
    case gpu_fixture_command::omit_instance_version:
        omit_instance_version = true;
        break;
    case gpu_fixture_command::fail_next_device_creation:
        fail_device_creation = true;
        break;
    case gpu_fixture_command::refuse_next_pipeline_cache_seed:
        refuse_cache_seed = true;
        break;
    case gpu_fixture_command::fail_next_shader_creation:
        fail_shader_creation = true;
        break;
    case gpu_fixture_command::observe_shader_modes:
        shader_modes_seen = {};
        compute_shader_words.clear();
        observe_shader_modes = true;
        break;
    case gpu_fixture_command::hold_descriptor_allocation:
        hold_descriptor_allocation = true;
        descriptor_allocation_entered = false;
        break;
    case gpu_fixture_command::await_descriptor_allocation:
        changed.wait(lock, [] { return descriptor_allocation_entered || !hold_descriptor_allocation; });
        break;
    case gpu_fixture_command::release_descriptor_allocation:
        hold_descriptor_allocation = false;
        changed.notify_all();
        break;
    case gpu_fixture_command::fail_next_descriptor_free:
        fail_descriptor_free = true;
        break;
    case gpu_fixture_command::limit_pipeline_descriptors:
        limit_next_pipeline_descriptors = true;
        break;
    case gpu_fixture_command::hold_compute_recording:
        hold_compute_recording = true;
        compute_recording_entered = false;
        break;
    case gpu_fixture_command::await_compute_recording:
        changed.wait(lock, [] { return compute_recording_entered || !hold_compute_recording; });
        break;
    case gpu_fixture_command::release_compute_recording:
        hold_compute_recording = false;
        changed.notify_all();
        break;
    case gpu_fixture_command::limit_compute_dynamic_uniforms:
        next_compute_limit = compute_limit::dynamic_uniforms;
        break;
    case gpu_fixture_command::limit_compute_stage_images:
        next_compute_limit = compute_limit::stage_images;
        break;
    case gpu_fixture_command::limit_compute_layout_images:
        next_compute_limit = compute_limit::layout_images;
        break;
    case gpu_fixture_command::disable_bgra8_blending:
        disable_next_bgra8_blending = true;
        break;
    case gpu_fixture_command::deny_linear_mipmap_filter:
        next_denied_mipmap_feature = khaoz::gpu::abi_u32(VK_FORMAT_FEATURE_SAMPLED_IMAGE_FILTER_LINEAR_BIT);
        break;
    case gpu_fixture_command::deny_mipmap_blit_source:
        next_denied_mipmap_feature = khaoz::gpu::abi_u32(VK_FORMAT_FEATURE_BLIT_SRC_BIT);
        break;
    case gpu_fixture_command::deny_mipmap_blit_destination:
        next_denied_mipmap_feature = khaoz::gpu::abi_u32(VK_FORMAT_FEATURE_BLIT_DST_BIT);
        break;
    case gpu_fixture_command::hold_setup_end:
        setup_end_pause.arm();
        break;
    case gpu_fixture_command::await_setup_end:
        setup_end_pause.await(lock);
        break;
    case gpu_fixture_command::release_setup_end:
        setup_end_pause.release();
        break;
    case gpu_fixture_command::hold_staging_destroy:
        staging_destroy_pause.arm();
        break;
    case gpu_fixture_command::await_staging_destroy:
        staging_destroy_pause.await(lock);
        break;
    case gpu_fixture_command::release_staging_destroy:
        staging_destroy_pause.release();
        break;
    case gpu_fixture_command::hold_staging_map:
        staging_map_pause.arm();
        break;
    case gpu_fixture_command::await_staging_map:
        staging_map_pause.await(lock);
        break;
    case gpu_fixture_command::release_staging_map:
        staging_map_pause.release();
        break;
    case gpu_fixture_command::allow_null_device_lookups:
        allow_null_device_lookups = true;
        break;
    case gpu_fixture_command::permit_sampled_storage_queries:
        deny_sampled_storage_combination = false;
        break;
    case gpu_fixture_command::advertise_four_samples:
        advertise_next_four_samples = true;
        break;
    case gpu_fixture_command::fail_next_image_creation:
        image_creations.until_failure = 1;
        break;
    case gpu_fixture_command::fail_third_image_creation:
        image_creations.until_failure = 3;
        break;
    case gpu_fixture_command::fail_next_buffer_creation:
        buffer_creations.until_failure = 1;
        break;
    case gpu_fixture_command::fail_second_buffer_creation:
        buffer_creations.until_failure = 2;
        break;
    case gpu_fixture_command::fail_next_two_buffer_creations:
        buffer_creations.until_failure = 1;
        buffer_creations.fails_twice = true;
        break;
    case gpu_fixture_command::fail_next_two_image_creations:
        image_creations.until_failure = 1;
        image_creations.fails_twice = true;
        break;
    case gpu_fixture_command::fail_next_descriptor_allocation:
        descriptor_creations.until_failure = 1;
        break;
    case gpu_fixture_command::fail_fourth_descriptor_allocation:
        descriptor_creations.until_failure = 4;
        break;
    case gpu_fixture_command::delay_image_failure:
        ++image_creations.until_failure;
        break;
    case gpu_fixture_command::delay_descriptor_failure:
        ++descriptor_creations.until_failure;
        break;
    case gpu_fixture_command::delay_pipeline_failure:
        ++pipeline_creations.until_failure;
        break;
    case gpu_fixture_command::delay_buffer_failure:
        ++buffer_creations.until_failure;
        break;
    case gpu_fixture_command::delay_sampler_failure:
        ++sampler_creations.until_failure;
        break;
    case gpu_fixture_command::delay_submission_failure:
        ++submission_requests.until_failure;
        break;
    case gpu_fixture_command::witness_recorded_commands:
        recorded_commands.arm(true);
        break;
    case gpu_fixture_command::observe_recorded_commands:
        recorded_commands.arm(false);
        break;
    case gpu_fixture_command::deny_cube_arrays:
        deny_next_cube_arrays = true;
        break;
    case gpu_fixture_command::deny_sampled_storage_combination:
        deny_next_sampled_storage_combination = true;
        break;
    case gpu_fixture_command::deny_mip_transfer_chain:
        deny_next_mip_transfer_chain = true;
        break;
    case gpu_fixture_command::observe_mipmap_view:
        mipmaps.arm();
        break;
    case gpu_fixture_command::limit_color_attachments:
        limit_next_color_attachments = true;
        break;
    case gpu_fixture_command::limit_fragment_storage:
        limit_next_fragment_storage = true;
        break;
    case gpu_fixture_command::disable_timestamps:
        disable_next_timestamps = true;
        break;
    case gpu_fixture_command::advertise_pipeline_executables:
    case gpu_fixture_command::omit_pipeline_executable_feature:
        executables.request(command == gpu_fixture_command::advertise_pipeline_executables);
        break;
    case gpu_fixture_command::zero_executable_statistics:
        executables.request_statistics(khaoz::gpu::test::pipeline_executable_profile::statistics_mode::empty);
        break;
    case gpu_fixture_command::malformed_executable_statistic:
        executables.request_statistics(khaoz::gpu::test::pipeline_executable_profile::statistics_mode::malformed);
        break;
    case gpu_fixture_command::require_idle_for_timestamp_queries:
        timestamps.require_idle();
        break;
    case gpu_fixture_command::observe_timestamp_tail:
        timestamps.arm();
        break;
    case gpu_fixture_command::hold_completion_counter:
    case gpu_fixture_command::hold_fault_counter:
        hold_counter = true;
        return_fault_after_counter = command == gpu_fixture_command::hold_fault_counter;
        counter_entered = false;
        break;
    case gpu_fixture_command::await_fault_counter:
        changed.wait(lock, [] { return counter_entered; });
        break;
    case gpu_fixture_command::release_fault_counter:
        hold_counter = false;
        changed.notify_all();
        break;
    case gpu_fixture_command::lose_next_timestamp_read:
        lose_timestamp_read = true;
        break;
    case gpu_fixture_command::attachment_profile:
        next_attachment_profile = true;
        break;
    case gpu_fixture_command::observe_next_buffer_write:
    case gpu_fixture_command::observe_next_vertex_write:
    case gpu_fixture_command::observe_next_index_write:
        write_observer = {};
        write_observer.armed = true;
        if (command == gpu_fixture_command::observe_next_vertex_write)
            write_observer.read = buffer_read::vertex;
        if (command == gpu_fixture_command::observe_next_index_write)
            write_observer.read = buffer_read::index;
        break;
    case gpu_fixture_command::portability_bias_on:
        portability.request_bias(true);
        break;
    case gpu_fixture_command::portability_bias_off:
        portability.request_bias(false);
        break;
    case gpu_fixture_command::vertex_layout_profile:
        portability.request();
        break;
    case gpu_fixture_command::observe_readback_copy:
        readback = {};
        readback.armed = true;
        break;
    case gpu_fixture_command::hide_coherent_memory:
        hidden_coherent_memory = true;
        invalidated_ranges = 0;
        break;
    case gpu_fixture_command::show_coherent_memory:
        hidden_coherent_memory = false;
        break;
    case gpu_fixture_command::observe_transfer_source:
        transfer_source.arm();
        break;
    case gpu_fixture_command::observe_setup_texture:
        setup_texture.arm();
        break;
    case gpu_fixture_command::observe_upload_target:
        upload_target.arm();
        break;
    case gpu_fixture_command::enable_legacy_dispatch:
        legacy_dispatch = true;
        break;
    case gpu_fixture_command::disable_legacy_dispatch:
        legacy_dispatch = false;
        break;
    case gpu_fixture_command::observe_geometry_lifetime:
        geometry_observer = {};
        geometry_observer.armed = true;
        break;
    }
}

extern "C" __attribute__((visibility("default"))) void gpu_fixture_watch_material_samplers(uint32_t enabled) {
    std::lock_guard lock(control);
    if (enabled != 0)
        material_samplers.emplace();
    else
        material_samplers.reset();
}

extern "C" __attribute__((visibility("default"))) void gpu_fixture_take_material_samplers(float* receivers) {
    std::lock_guard lock(control);
    const auto values = material_samplers ? material_samplers->take() : std::array<float, 2>{};
    std::ranges::copy(values, receivers);
}

extern "C" __attribute__((visibility("default"))) uint32_t gpu_fixture_watch_image_uploads(uint32_t begin) {
    std::lock_guard lock(control);
    observe_image_uploads = begin != 0;
    if (observe_image_uploads)
        uploaded_images.clear();
    return static_cast<uint32_t>(uploaded_images.size());
}

extern "C" __attribute__((visibility("default"))) void gpu_fixture_mipmap_view_state(gpu_fixture_mipmap_state* out) {
    std::lock_guard lock(control);
    *out = {mipmaps.live(), mipmaps.ordered(), mipmaps.pass_broken(), mipmaps.adjacent_blits_ordered()};
}

extern "C" __attribute__((visibility("default"))) float gpu_fixture_sampler_lod_bias() {
    return portability.sampler_bias();
}

extern "C" __attribute__((visibility("default"))) uint32_t gpu_fixture_pipelines_share_cache() {
    const std::lock_guard lock(control);
    return graphics_cache != VK_NULL_HANDLE && graphics_cache == compute_cache ? 1 : 0;
}

extern "C" __attribute__((visibility("default"))) uint32_t gpu_fixture_recorded_commands() {
    std::lock_guard lock(control);
    return recorded_commands.disarm();
}

extern "C" __attribute__((visibility("default"))) uint32_t gpu_fixture_begun_renderings() {
    std::lock_guard lock(control);
    return begun_renderings;
}

extern "C" __attribute__((visibility("default"))) void
gpu_fixture_setup_texture_state(gpu_fixture_setup_lifetime* out) {
    std::lock_guard lock(control);
    *out = setup_texture.state();
}

extern "C" __attribute__((visibility("default"))) void gpu_fixture_count_live_objects(gpu_fixture_live_objects* out) {
    std::lock_guard lock(control);
    *out = live_objects;
}

extern "C" __attribute__((visibility("default"))) uint32_t gpu_fixture_count_live_buffers() {
    std::lock_guard lock(control);
    return live_buffers;
}

extern "C" __attribute__((visibility("default"))) uint32_t gpu_fixture_count_live_samplers() {
    std::lock_guard lock(control);
    return live_samplers;
}

extern "C" __attribute__((visibility("default"))) uint32_t gpu_fixture_count_submissions() {
    std::lock_guard lock(control);
    return submissions;
}

extern "C" __attribute__((visibility("default"))) void gpu_fixture_count_creations(gpu_fixture_creations* out) {
    std::lock_guard lock(control);
    *out = {.images = image_creations.requests,
            .buffers = buffer_creations.requests,
            .descriptor_sets = descriptor_creations.requests,
            .pipelines = pipeline_creations.requests};
}

extern "C" __attribute__((visibility("default"))) VkResult gpu_fixture_complete_first_submission() {
    submission_completion completion{};
    VkDevice device{};
    {
        const std::lock_guard queue_lock(queue_calls);
        std::lock_guard lock(control);
        if (live_devices.empty())
            return VK_ERROR_INITIALIZATION_FAILED;
        auto& owner = live_devices.back();
        if (owner.first_completion.semaphore == VK_NULL_HANDLE || owner.accepted < 2)
            return VK_ERROR_INITIALIZATION_FAILED;
        device = owner.device;
        completion = owner.first_completion;
        const auto result = release(owner, 1);
        if (result != VK_SUCCESS)
            return result;
    }
    return wait_for_completion(device, completion);
}

extern "C" __attribute__((visibility("default"))) void gpu_fixture_upload_target_state(uint32_t* out) {
    std::lock_guard lock(control);
    *out = upload_target.code();
}

extern "C" __attribute__((visibility("default"))) uint32_t gpu_fixture_transfer_source_state() {
    std::lock_guard lock(control);
    return transfer_source.code();
}

extern "C" __attribute__((visibility("default"))) uint32_t gpu_fixture_timestamp_tail_ordered() {
    std::lock_guard lock(control);
    return timestamps.ordered() ? 1u : 0u;
}

extern "C" __attribute__((visibility("default"))) int32_t gpu_fixture_complete_submitted_work() {
    VkDevice device{};
    submission_completion completion{};
    {
        const std::lock_guard queue_lock(queue_calls);
        std::lock_guard lock(control);
        if (live_devices.empty())
            return VK_NOT_READY;
        auto& owner = live_devices.back();
        device = owner.device;
        completion = owner.last_completion;
        if (completion.semaphore == VK_NULL_HANDLE)
            return VK_NOT_READY;
        const auto result = release(owner, owner.accepted);
        if (result != VK_SUCCESS)
            return result;
    }
    return wait_for_completion(device, completion);
}

extern "C" __attribute__((visibility("default"))) void
gpu_fixture_geometry_lifetime_state(gpu_fixture_geometry_lifetime* out) {
    std::lock_guard lock(control);
    *out = geometry_observer.lifetime;
}

extern "C" __attribute__((visibility("default"))) void gpu_fixture_last_buffer_write(gpu_fixture_buffer_write* out) {
    std::lock_guard lock(control);
    *out = write_observer.result;
}

extern "C" __attribute__((visibility("default"))) uint32_t gpu_fixture_readback_state() {
    std::lock_guard lock(control);
    return static_cast<uint32_t>(readback.state);
}

extern "C" __attribute__((visibility("default"))) uint32_t gpu_fixture_invalidated_ranges() {
    std::lock_guard lock(control);
    return invalidated_ranges;
}

extern "C" __attribute__((visibility("default"))) void gpu_fixture_shader_modes(shader_modes* modes) {
    std::lock_guard lock(control);
    *modes = shader_modes_seen;
}

extern "C" __attribute__((visibility("default"))) size_t gpu_fixture_compute_module(uint8_t* bytes, size_t capacity) {
    std::lock_guard lock(control);
    const size_t size = compute_shader_words.size() * sizeof(uint32_t);
    if (size != 0 && bytes != nullptr && capacity >= size)
        std::memcpy(bytes, compute_shader_words.data(), size);
    return size;
}

extern "C" __attribute__((visibility("default"))) void gpu_fixture_last_pipeline(gpu_fixture_pipeline_info* info) {
    std::lock_guard lock(control);
    *info = last_pipeline;
}

extern "C" __attribute__((visibility("default"))) void
gpu_fixture_last_depth_rendering(gpu_fixture_depth_rendering* info) {
    std::lock_guard lock(control);
    *info = last_depth_rendering;
}

extern "C" __attribute__((visibility("default"))) void
gpu_fixture_last_attachment_initialization(gpu_fixture_attachment_initialization* info) {
    std::lock_guard lock(control);
    *info = last_attachment_initialization;
}

namespace {

VKAPI_ATTR VkResult VKAPI_CALL no_present_queue(VkPhysicalDevice, uint32_t, VkSurfaceKHR, VkBool32* supported) {
    *supported = VK_FALSE;
    return VK_SUCCESS;
}

void hide_coherent(VkPhysicalDeviceMemoryProperties& memory) {
    std::lock_guard lock(control);
    if (!hidden_coherent_memory)
        return;
    for (auto& type : std::span(memory.memoryTypes, memory.memoryTypeCount))
        type.propertyFlags &= ~static_cast<VkMemoryPropertyFlags>(VK_MEMORY_PROPERTY_HOST_COHERENT_BIT);
}

VKAPI_ATTR void VKAPI_CALL memory_properties(VkPhysicalDevice adapter, VkPhysicalDeviceMemoryProperties* out) {
    trampoline<PFN_vkGetPhysicalDeviceMemoryProperties>("vkGetPhysicalDeviceMemoryProperties")(adapter, out);
    hide_coherent(*out);
}

VKAPI_ATTR void VKAPI_CALL memory_properties2(VkPhysicalDevice adapter, VkPhysicalDeviceMemoryProperties2* out) {
    trampoline<PFN_vkGetPhysicalDeviceMemoryProperties2>("vkGetPhysicalDeviceMemoryProperties2")(adapter, out);
    hide_coherent(out->memoryProperties);
}

PFN_vkVoidFunction instance_dispatch(VkInstance instance, const char* name) {
    using khaoz::gpu::test::hidden_present_fences;
    // Held submissions would stall a real window, so this profile bypasses every other interception.
    if (hidden_present_fences::requested())
        return system_driver().ready() ? hidden_present_fences::dispatch(system_driver(), instance, name) : nullptr;
    const std::string_view symbol{name};
    if (symbol == "vkEnumerateInstanceVersion") {
        if (std::exchange(omit_instance_version, false))
            return nullptr;
        if (std::exchange(fail_instance_version, false))
            return entry_point<PFN_vkVoidFunction>(fail_version);
        if (std::exchange(limit_instance_version, false))
            return entry_point<PFN_vkVoidFunction>(old_version);
        if (std::exchange(report_supported_version, false))
            return entry_point<PFN_vkVoidFunction>(supported_version);
    }
    if (instance == VK_NULL_HANDLE) {
        if (symbol == "vkCreateInstance" && std::exchange(omit_create_instance, false))
            return nullptr;
        if (symbol == "vkEnumerateInstanceExtensionProperties" && std::exchange(omit_instance_extensions, false))
            return nullptr;
        if (symbol == "vkEnumerateInstanceLayerProperties" && std::exchange(omit_instance_layers, false))
            return nullptr;
    }
    if (!system_driver().ready())
        return nullptr;
    if (symbol == "vkCreateInstance")
        return entry_point<PFN_vkVoidFunction>(create_instance);
    if (symbol == "vkDestroyInstance" && instance != VK_NULL_HANDLE)
        return entry_point<PFN_vkVoidFunction>(destroy_instance);
    if (symbol == "vkEnumerateDeviceExtensionProperties")
        return entry_point<PFN_vkVoidFunction>(device_extensions);
    if (symbol == "vkCreateDevice" && instance != VK_NULL_HANDLE)
        return entry_point<PFN_vkVoidFunction>(create_device);
    if (symbol == "vkEnumeratePhysicalDevices")
        return entry_point<PFN_vkVoidFunction>(enumerate_devices);
    if (symbol == "vkGetPhysicalDeviceMemoryProperties")
        return entry_point<PFN_vkVoidFunction>(memory_properties);
    if (symbol == "vkGetPhysicalDeviceMemoryProperties2" || symbol == "vkGetPhysicalDeviceMemoryProperties2KHR")
        return entry_point<PFN_vkVoidFunction>(memory_properties2);
    if (symbol == "vkGetPhysicalDeviceProperties2")
        return entry_point<PFN_vkVoidFunction>(properties);
    if (symbol == "vkGetPhysicalDeviceProperties")
        return entry_point<PFN_vkVoidFunction>(core_properties);
    if (symbol == "vkGetPhysicalDeviceImageFormatProperties")
        return entry_point<PFN_vkVoidFunction>(image_format_properties);
    if (symbol == "vkGetPhysicalDeviceFormatProperties")
        return entry_point<PFN_vkVoidFunction>(format_properties);
    if (symbol == "vkGetPhysicalDeviceFeatures")
        return entry_point<PFN_vkVoidFunction>(core_features);
    if (symbol == "vkGetPhysicalDeviceFeatures2")
        return entry_point<PFN_vkVoidFunction>(features);
    if (instance != VK_NULL_HANDLE) {
        if (symbol == "vkGetPhysicalDeviceSurfaceSupportKHR") {
            const auto* deny = std::getenv("KE_GPU_FIXTURE_NO_PRESENT_QUEUE");
            if (deny != nullptr && std::string_view{deny} == "1")
                return entry_point<PFN_vkVoidFunction>(no_present_queue);
        }
        if (symbol == "vkGetDeviceProcAddr")
            return entry_point<PFN_vkVoidFunction>(device_dispatch);
        if (const auto intercepted = device_interception(symbol); intercepted != nullptr) {
            if (!driver_may_lack(symbol) || system_driver().instance(instance, name) != nullptr)
                return intercepted;
            return nullptr;
        }
    }
    return system_driver().instance(instance, name);
}

} // namespace

extern "C" __attribute__((visibility("default"))) VKAPI_ATTR PFN_vkVoidFunction VKAPI_CALL
vkGetInstanceProcAddr(VkInstance instance, const char* name) {
    std::lock_guard lock(control);
    return instance_dispatch(instance, name);
}

extern "C" __attribute__((visibility("default"))) VKAPI_ATTR PFN_vkVoidFunction VKAPI_CALL
vkGetDeviceProcAddr(VkDevice device, const char* name) {
    if (device != VK_NULL_HANDLE)
        return device_dispatch(device, name);

    const std::string_view symbol{name};
    std::lock_guard lock(control);
    // Silk also looks for global and instance entries through its device resolver.
    if (legacy_dispatch) {
        if (symbol == "vkGetInstanceProcAddr")
            return entry_point<PFN_vkVoidFunction>(vkGetInstanceProcAddr);
        if (symbol == "vkGetDeviceProcAddr")
            return entry_point<PFN_vkVoidFunction>(vkGetDeviceProcAddr);
        if (const auto instance = latest_instance();
            instance != VK_NULL_HANDLE && symbol != "vkEnumerateInstanceVersion" && symbol != "vkCreateInstance" &&
            symbol != "vkEnumerateInstanceExtensionProperties" && symbol != "vkEnumerateInstanceLayerProperties")
            return instance_dispatch(instance, name);
    } else if (allow_null_device_lookups) {
        if (!live_devices.empty()) {
            if (const auto address = live_device_dispatch(live_devices.back().device, name); address != nullptr)
                return address;
        }
        if (const auto instance = latest_instance(); instance != VK_NULL_HANDLE) {
            if (const auto address = instance_dispatch(instance, name); address != nullptr)
                return address;
        }
    } else {
        require_fixture_device(device, name);
    }
    return instance_dispatch(VK_NULL_HANDLE, name);
}

extern "C" __attribute__((visibility("default"))) void gpu_fixture_upload_state_read(gpu_fixture_upload_state* out) {
    std::lock_guard lock(control);
    *out = upload.state;
}

extern "C" __attribute__((visibility("default"))) uint64_t gpu_fixture_compiler_pipeline() {
    return std::bit_cast<uint64_t>(executables.captured());
}

extern "C" __attribute__((visibility("default"))) void
gpu_fixture_compiler_scenario(khaoz::gpu::test::pipeline_executable_profile::enumeration_case value) {
    executables.scenario(value);
}

extern "C" __attribute__((visibility("default"))) void gpu_fixture_compiler_float(double value) {
    executables.float_statistic(value);
}

extern "C" __attribute__((visibility("default"))) void gpu_fixture_compiler_loss(uint32_t step) {
    executables.lose_at(step);
}

extern "C" __attribute__((visibility("default"))) VkResult
gpu_fixture_compiler_properties(VkPipeline pipeline, uint32_t* count, VkPipelineExecutablePropertiesKHR* rows) {
    return executables.properties(pipeline, count, rows);
}

extern "C" __attribute__((visibility("default"))) VkResult gpu_fixture_compiler_statistics(
    VkPipeline pipeline, uint32_t executable, uint32_t* count, VkPipelineExecutableStatisticKHR* rows) {
    VkPipelineExecutableInfoKHR info{};
    info.pipeline = pipeline;
    info.executableIndex = executable;
    return executables.statistics(info, count, rows);
}
