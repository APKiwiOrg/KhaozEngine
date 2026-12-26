#include "dispatch.hpp"
#include "swapchain_generation.hpp"

#include <algorithm>
#include <cstring>
#include <utility>

namespace khaoz::vulkan {
namespace {

using gpu::abi_u32;

khaoz_gpu_presentation_snapshot empty_snapshot() {
    khaoz_gpu_presentation_snapshot snapshot{};
    snapshot.size = sizeof(snapshot);
    snapshot.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    return snapshot;
}

VkSemaphoreSubmitInfo semaphore_op(VkSemaphore semaphore, uint64_t sequence = 0) {
    auto desc = info<VkSemaphoreSubmitInfo>(VK_STRUCTURE_TYPE_SEMAPHORE_SUBMIT_INFO);
    desc.semaphore = semaphore;
    desc.value = sequence;
    desc.stageMask = VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT;
    return desc;
}

class owner_call {
  public:
    explicit owner_call(bool& active) : active_(active) { active_ = true; }
    ~owner_call() { active_ = false; }
    owner_call(const owner_call&) = delete;
    owner_call& operator=(const owner_call&) = delete;

  private:
    bool& active_;
};

} // namespace

void device::start_window_frames() {
    if (!present_fences_.requested)
        return;
    try {
        window_frames_.framebuffer_token =
            gpu::registry().add(token_, KHAOZ_GPU_KIND_FRAMEBUFFER, std::make_shared<framebuffer>());
        const owner_call opening{window_frames_.owner_call_active};
        if (window_frames_.generation == nullptr) {
            ensure_window_orphan();
        } else {
            const auto result = acquire_window_frame();
            apply_window_result(result, {"vkAcquireNextImageKHR", "Could not acquire the first swapchain image"});
            if (result == VK_ERROR_OUT_OF_DATE_KHR) {
                recreate_window_generation(window_frames_.requested);
                collect_window_generations();
                if (window_frames_.generation != nullptr)
                    apply_window_result(acquire_window_frame(),
                                        {"vkAcquireNextImageKHR", "Could not reacquire an image"});
            }
            if (window_frames_.surface_lost)
                withdraw_window_generation();
            if (window_frames_.generation == nullptr || window_frames_.driver_result == VK_ERROR_OUT_OF_DATE_KHR)
                ensure_window_orphan();
        }
    } catch (...) {
        gpu::registry().rollback_presentation({.device = token_, .framebuffer = window_frames_.framebuffer_token});
        release();
        throw;
    }
}

khaoz_gpu_presentation_snapshot device::presentation_snapshot() const {
    const auto& frames = window_frames_;
    const auto& generation = frames.generation;
    if (frames.framebuffer_token == 0)
        return empty_snapshot();

    uint32_t flags{};
    if (frames.applied.vsync)
        flags |= KHAOZ_GPU_PRESENTATION_VSYNC;
    if (frames.drawable())
        flags |= KHAOZ_GPU_PRESENTATION_DRAWABLE;
    if (frames.capture_supported)
        flags |= KHAOZ_GPU_PRESENTATION_CAPTURE_SUPPORTED;
    if (frames.copyable())
        flags |= KHAOZ_GPU_PRESENTATION_CAPTURE_ENABLED;
    if (frames.requested.capture)
        flags |= KHAOZ_GPU_PRESENTATION_CAPTURE_REQUESTED;
    if (frames.recreate_pending())
        flags |= KHAOZ_GPU_PRESENTATION_RECREATE_PENDING;
    if (frames.surface_lost)
        flags |= KHAOZ_GPU_PRESENTATION_SURFACE_LOST;
    const auto extent = frames.current != nullptr  ? frames.current->extent
                        : frames.orphan != nullptr ? frames.orphan->extent
                        : generation != nullptr    ? generation->extent
                                                   : VkExtent2D{};
    return {sizeof(khaoz_gpu_presentation_snapshot),
            KHAOZ_GPU_DESCRIPTOR_VERSION,
            frames.framebuffer_token,
            frames.generation_id,
            frames.sequence,
            frames.acquisitions,
            frames.image_submissions,
            frames.presents,
            extent.width,
            extent.height,
            frames.format.value_or(0),
            flags,
            frames.driver_result,
            0};
}

khaoz_gpu_presentation_snapshot_v2 device::presentation_observation() const {
    auto observation = khaoz_gpu_presentation_snapshot_v2{
        .legacy = presentation_snapshot(),
        .present_attempts = window_frames_.present_attempts,
        .present_result = window_frames_.present_result,
        .graphics_queue_family = UINT32_MAX,
        .present_queue_family = UINT32_MAX,
        .driver_id = abi_u32(physical.driver_id),
        .api_version = physical.properties.apiVersion,
        .present_mode = UINT32_MAX,
        .driver_uuid = {},
        .instance_api_version = instance_api_version_,
        .instance_features = instance_features_,
        .device_features = device_features_,
        .supported_mode_count = 0,
        .supported_modes = {},
    };
    observation.legacy.size = sizeof(observation);
    if (physical.presentation) {
        observation.graphics_queue_family = physical.presentation->graphics_family;
        observation.present_queue_family = physical.presentation->present_family;
    }
    if (const auto& generation = window_frames_.generation) {
        observation.present_mode = abi_u32(generation->present_mode);
        const auto& modes = generation->supported_modes;
        observation.supported_mode_count = static_cast<uint32_t>(modes.size());
        const auto count = std::min(modes.size(), std::size(observation.supported_modes));
        std::ranges::transform(std::span{modes}.first(count), observation.supported_modes,
                               [](VkPresentModeKHR mode) { return abi_u32(mode); });
    }
    std::ranges::copy(physical.driver_uuid, observation.driver_uuid);
    return observation;
}

std::shared_ptr<const framebuffer> device::resolve_framebuffer(khaoz_gpu_handle id) const {
    auto target = gpu::registry().get<framebuffer>(token_, id, KHAOZ_GPU_KIND_FRAMEBUFFER);
    if (!owns_presentation_framebuffer(id))
        return target;
    const auto& frames = window_frames_;
    if (!frames.close_pending && !frames.present_signal_queued) {
        if (frames.current != nullptr)
            return frames.current;
        if (frames.orphan != nullptr)
            return frames.orphan;
    }
    gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_WINDOW_FRAME_UNAVAILABLE,
                "The window has no renderable frame", id);
}

bool device::owns_presentation_framebuffer(khaoz_gpu_handle id) const noexcept {
    return id != 0 && id == window_frames_.framebuffer_token;
}

void device::require_current_frame(const recording& work, khaoz_gpu_handle commands) const {
    const auto& bound = work.bound_frame();
    const auto& current = window_frames_.current;
    if (bound != nullptr && (current == nullptr || bound != current->presentation ||
                             window_frames_.present_signal_queued || window_frames_.close_pending)) {
        khaoz_gpu_refusal details{};
        details.reason = abi_u32(KHAOZ_GPU_REASON_WINDOW_FRAME_STALE);
        details.subject = commands;
        details.dynamic_offset.ring_base = bound->sequence;
        details.limit = window_frames_.sequence;
        throw gpu::refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The command list targets a retired frame"};
    }
}

frame_submit_sync device::window_submit_sync(const recording& work) const noexcept {
    if (!work.writes_presentation() || window_frames_.last_writer != 0)
        return {};
    const auto& frame = *work.bound_frame();
    const auto& image = frame.generation->images[frame.image_index];
    return {frame.generation->acquires[frame.acquire_slot].semaphore,
            image.initialized ? VK_NULL_HANDLE : image.initializer->commands};
}

void device::publish_image_writer(const recording& work, uint64_t sequence) noexcept {
    if (!work.writes_presentation())
        return;
    const auto& frame = *work.bound_frame();
    if (window_frames_.last_writer == 0) {
        frame.generation->acquires[frame.acquire_slot].consumed_at = sequence;
        frame.generation->images[frame.image_index].initialized = true;
    }
    frame.generation->graphics_through = sequence;
    window_frames_.last_writer = sequence;
    ++window_frames_.image_submissions;
}

VkResult device::acquire_window_frame() {
    auto& frames = window_frames_;
    const auto& generation = frames.generation;
    auto& slot = generation->acquires[frames.next_acquire];
    if (slot.consumed_at > completed()) {
        query_completion(slot.consumed_at);
        if (!wait_for_timeline({slot.consumed_at, window_wait_ns}))
            return VK_TIMEOUT;
    }

    auto frame = std::make_shared<presentation_frame>();
    frame->generation = generation;
    frame->acquire_slot = frames.next_acquire;
    auto target = std::make_shared<framebuffer>();
    target->presentation = frame;
    target->extent = generation->extent;
    target->sample_count = window_sample_count;

    auto result =
        api.vkAcquireNextImageKHR(handle, generation->handle, 0, slot.semaphore, VK_NULL_HANDLE, &frame->image_index);
    if (result == VK_NOT_READY) {
        auto* counter = counters_ != nullptr ? &counters_->acquires : nullptr;
        const auto start =
            counter != nullptr ? gpu::wait_counter::clock::now() : gpu::wait_counter::clock::time_point{};
        result = api.vkAcquireNextImageKHR(handle, generation->handle, window_wait_ns, slot.semaphore, VK_NULL_HANDLE,
                                           &frame->image_index);
        if (counter != nullptr)
            counter->record(start);
    }
    if (result != VK_SUCCESS && result != VK_SUBOPTIMAL_KHR)
        return result;

    std::shared_ptr<framebuffer> orphan;
    {
        std::lock_guard state(mutex);
        frames.next_acquire = (frames.next_acquire + 1) % generation->acquires.size();
        frame->sequence = ++frames.sequence;
        ++frames.acquisitions;
        frames.current = std::move(target);
        orphan = std::move(frames.orphan);
    }
    return result;
}

void device::require_window_call_idle() const {
    require_window_owner();
    if (window_frames_.owner_call_active)
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY,
                    "The window owner is already in a presentation call", token_);
}

void device::require_queue_available() const {
    if (!queue_available())
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY,
                    "The Vulkan queue is presenting a window frame", token_);
}

bool device::queue_available() const noexcept { return !window_frames_.queue_present_active; }

VkResult device::submit_window_sync(VkSemaphore wait, uint64_t value, VkSemaphore signal) {
    const auto prior = submitted_.load();
    if (prior == std::numeric_limits<uint64_t>::max())
        return VK_ERROR_UNKNOWN;
    const auto pending = prior + 1;
    const auto acquire = semaphore_op(wait, value);
    const auto timeline_signal = semaphore_op(timeline_, pending);
    const auto binary_signal = semaphore_op(signal);
    auto batch = info<VkSubmitInfo2>(VK_STRUCTURE_TYPE_SUBMIT_INFO_2);
    batch.signalSemaphoreInfoCount = 1;
    batch.pSignalSemaphoreInfos = &timeline_signal;
    std::array submissions{batch, batch};
    submissions.front().waitSemaphoreInfoCount = 1;
    submissions.front().pWaitSemaphoreInfos = &acquire;
    // Signals in the same batch are unordered, so the timeline follows the binary signal in its own batch.
    if (signal != VK_NULL_HANDLE)
        submissions.front().pSignalSemaphoreInfos = &binary_signal;
    const uint32_t count = signal != VK_NULL_HANDLE ? 2u : 1u;
    const auto result = api.vkQueueSubmit2(queue_, count, submissions.data(), VK_NULL_HANDLE);
    if (result == VK_SUCCESS)
        submitted_.store(pending);
    else if (result != VK_ERROR_OUT_OF_HOST_MEMORY && result != VK_ERROR_OUT_OF_DEVICE_MEMORY)
        publish_fault(result, "vkQueueSubmit2");
    return result;
}

VkResult device::present_acquired_frame() {
    auto& frames = window_frames_;
    std::unique_lock queue(submission_gate);
    std::unique_lock state(mutex);
    const auto target = frames.current;
    const auto last_writer = frames.last_writer;
    if (target == nullptr || last_writer == 0)
        return VK_SUCCESS;
    const auto& frame = *target->presentation;
    auto& image = frame.generation->images[frame.image_index];
    state.unlock();
    const bool fenced = has_present_fences();
    if (!frames.present_signal_queued) {
        // Without a fence, the acquire that the writer waited on already ended the image's previous present wait.
        // https://docs.vulkan.org/guide/latest/swapchain_semaphore_reuse.html
        if (fenced && image.present_pending) {
            const auto completed = api.vkWaitForFences(handle, 1, &image.presented, VK_TRUE, 0);
            if (completed == VK_TIMEOUT)
                return VK_NOT_READY;
            queue_check(completed, {"vkWaitForFences", "Could not check the previous present of the image"});
            image.present_pending = false;
        }
        if (fenced)
            queue_check(api.vkResetFences(handle, 1, &image.presented),
                        {"vkResetFences", "Could not reset the window present fence"});
        const auto queued = submit_window_sync(timeline_, last_writer, image.rendered);
        queue_check(queued, {"vkQueueSubmit2", "Could not signal the window presentation"});
        state.lock();
        frames.present_signal_queued = true;
        frame.generation->graphics_through = submitted_.load();
    } else {
        state.lock();
    }

    auto completion = info<VkSwapchainPresentFenceInfoKHR>(VK_STRUCTURE_TYPE_SWAPCHAIN_PRESENT_FENCE_INFO_KHR);
    completion.swapchainCount = 1;
    completion.pFences = &image.presented;
    auto present = info<VkPresentInfoKHR>(VK_STRUCTURE_TYPE_PRESENT_INFO_KHR);
    present.pNext = fenced ? &completion : nullptr;
    present.waitSemaphoreCount = 1;
    present.pWaitSemaphores = &image.rendered;
    present.swapchainCount = 1;
    present.pSwapchains = &frame.generation->handle;
    present.pImageIndices = &frame.image_index;

    // Win32 presentation can reenter the host through its message pump.
    frames.queue_present_active = true;
    state.unlock();
    queue.unlock();
    const auto result = api.vkQueuePresentKHR(present_queue_, &present);
    queue.lock();
    state.lock();
    frames.queue_present_active = false;
    ++frames.present_attempts;
    frames.present_result = result;
    // Out-of-date and surface-lost still enqueue the present wait and its completion fence.
    if (result != VK_ERROR_OUT_OF_HOST_MEMORY && result != VK_ERROR_OUT_OF_DEVICE_MEMORY) {
        image.present_pending = result != VK_ERROR_DEVICE_LOST;
        frames.present_signal_queued = false;
        frames.current.reset();
        frames.last_writer = 0;
        ++frames.sequence;
        if (result == VK_SUCCESS || result == VK_SUBOPTIMAL_KHR)
            ++frames.presents;
    }
    if (result == VK_ERROR_UNKNOWN || result == VK_ERROR_VALIDATION_FAILED_EXT)
        publish_fault(result, "vkQueuePresentKHR");
    return result;
}

void device::present_window_frame() {
    require_window_call_idle();
    const owner_call presenting{window_frames_.owner_call_active};
    auto& frames = window_frames_;

    const auto pixels = window_lease_->drawable();
    const auto request = [&] {
        std::lock_guard state(mutex);
        if (pixels.sequence != frames.host_sequence) {
            frames.host_sequence = pixels.sequence;
            const auto sequence = frames.requested.pixels.sequence + 1;
            frames.requested.pixels = pixels;
            frames.requested.pixels.sequence = sequence;
        }
        return frames.requested;
    }();

    collect_window_generations();
    if (request.pixels.available && !frames.surface_lost)
        apply_window_result(present_acquired_frame(), {"vkQueuePresentKHR", "Could not present the swapchain image"});
    if (frames.surface_lost) {
        withdraw_window_generation();
        ensure_window_orphan();
        return;
    }

    if (frames.invalidated || request != frames.applied)
        recreate_window_generation(request);
    if (frames.current == nullptr && frames.generation != nullptr) {
        auto acquired = acquire_window_frame();
        apply_window_result(acquired, {"vkAcquireNextImageKHR", "Could not acquire a swapchain image"});
        if (acquired == VK_ERROR_OUT_OF_DATE_KHR) {
            recreate_window_generation(request);
            if (frames.generation != nullptr)
                apply_window_result(acquire_window_frame(), {"vkAcquireNextImageKHR", "Could not reacquire an image"});
        }
    }
    if (frames.surface_lost)
        withdraw_window_generation();
    if (frames.generation == nullptr || frames.driver_result == VK_ERROR_OUT_OF_DATE_KHR)
        ensure_window_orphan();
    collect_window_generations();
}

} // namespace khaoz::vulkan

khaoz_status KHAOZ_CALL khaoz_gpu_device_read_presentation(khaoz_gpu_handle owner,
                                                           khaoz_gpu_presentation_snapshot* snapshot,
                                                           khaoz_gpu_refusal* refusal) {
    using namespace khaoz::gpu;
    return khaoz::vulkan::with_owner(owner, refusal, [&] {
        const auto backend = registry().get<backend_device>(0, owner, KHAOZ_GPU_KIND_DEVICE);
        uint32_t size{};
        if (snapshot != nullptr)
            std::memcpy(&size, snapshot, sizeof(size));
        const bool extended = size == sizeof(khaoz_gpu_presentation_snapshot_v2);
        if (!extended)
            static_cast<void>(descriptor(snapshot));
        else if (snapshot->version != KHAOZ_GPU_DESCRIPTOR_VERSION)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_DESCRIPTOR, "Invalid GPU descriptor version");
        if (backend->backend() != backend_kind::vulkan) {
            const auto frame = backend->read_presentation(owner);
            if (extended) {
                khaoz_gpu_presentation_snapshot_v2 absent{};
                absent.legacy = frame;
                absent.legacy.size = sizeof(absent);
                absent.present_attempts = frame.presents;
                absent.graphics_queue_family = absent.present_queue_family = absent.present_mode = UINT32_MAX;
                std::memcpy(static_cast<void*>(snapshot), &absent, sizeof(absent));
            } else {
                *snapshot = frame;
            }
            return;
        }
        const auto device = khaoz::vulkan::vulkan_device(backend);
        std::lock_guard state(device->mutex);
        device->require_operational();
        if (extended) {
            const auto observation = device->presentation_observation();
            std::memcpy(static_cast<void*>(snapshot), &observation, sizeof(observation));
        } else {
            *snapshot = device->presentation_snapshot();
        }
    });
}
