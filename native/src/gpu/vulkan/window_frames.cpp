#include "dispatch.hpp"
#include "swapchain_generation.hpp"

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

void device::configure_window_frames(bool vsync) {
    if (window_lease_ == nullptr || !surface_ || !physical.presentation)
        return;
    const auto pixels = window_lease_->drawable();
    if (!pixels.available)
        return;
    window_frames_.vsync = vsync;
    auto generation = std::make_shared<swapchain_generation>(*this);
    try {
        generation->open(instance_api_, surface_->get(), pixels, vsync, *physical.presentation);
    } catch (gpu::refusal_error& error) {
        if (error.details.reason == KHAOZ_GPU_REASON_WINDOW_SURFACE_PROFILE)
            error.details.actual_kind = window_kind_;
        throw;
    }
    window_frames_.generation = std::move(generation);
}

void device::start_window_frames() {
    if (window_frames_.generation == nullptr)
        return;
    try {
        window_frames_.framebuffer_token =
            gpu::registry().add(token_, KHAOZ_GPU_KIND_FRAMEBUFFER, std::make_shared<framebuffer>());
        const owner_call opening{window_frames_.owner_call_active};
        acquire_window_frame();
    } catch (...) {
        gpu::registry().rollback_presentation({.device = token_, .framebuffer = window_frames_.framebuffer_token});
        release();
        throw;
    }
}

khaoz_gpu_presentation_snapshot device::presentation_snapshot() const {
    const auto& frames = window_frames_;
    const auto& generation = frames.generation;
    if (generation == nullptr)
        return empty_snapshot();

    uint32_t flags{};
    if (frames.vsync)
        flags |= KHAOZ_GPU_PRESENTATION_VSYNC;
    if (frames.current != nullptr && !abandoned_acquire_)
        flags |= KHAOZ_GPU_PRESENTATION_DRAWABLE;
    if (generation->capture_supported)
        flags |= KHAOZ_GPU_PRESENTATION_CAPTURE_SUPPORTED;
    return {sizeof(khaoz_gpu_presentation_snapshot),
            KHAOZ_GPU_DESCRIPTOR_VERSION,
            frames.framebuffer_token,
            1,
            frames.sequence,
            frames.acquisitions,
            frames.image_submissions,
            frames.presents,
            generation->extent.width,
            generation->extent.height,
            generation->format,
            flags};
}

std::shared_ptr<const framebuffer> device::resolve_framebuffer(khaoz_gpu_handle id) const {
    auto target = gpu::registry().get<framebuffer>(token_, id, KHAOZ_GPU_KIND_FRAMEBUFFER);
    if (!owns_presentation_framebuffer(id))
        return target;
    if (window_frames_.current == nullptr || abandoned_acquire_)
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_WINDOW_FRAME_UNAVAILABLE,
                    "The window has no acquired frame", id);
    return window_frames_.current;
}

bool device::owns_presentation_framebuffer(khaoz_gpu_handle id) const noexcept {
    return id != 0 && id == window_frames_.framebuffer_token;
}

void device::require_current_frame(const recording& work, khaoz_gpu_handle commands) const {
    const auto& bound = work.bound_frame();
    const auto& current = window_frames_.current;
    if (bound != nullptr && (current == nullptr || bound != current->presentation || abandoned_acquire_)) {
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
    window_frames_.last_writer = sequence;
    ++window_frames_.image_submissions;
}

void device::acquire_window_frame() {
    auto& frames = window_frames_;
    const auto& generation = frames.generation;
    auto& slot = generation->acquires[frames.next_acquire];
    if (slot.consumed_at > completed()) {
        query_completion(slot.consumed_at);
        wait_for_timeline({slot.consumed_at, std::numeric_limits<uint64_t>::max()});
    }

    auto frame = std::make_shared<presentation_frame>();
    frame->generation = generation;
    frame->acquire_slot = frames.next_acquire;
    auto target = std::make_shared<framebuffer>();
    target->presentation = frame;
    target->extent = generation->extent;
    target->sample_count = 1;

    auto result =
        api.vkAcquireNextImageKHR(handle, generation->handle, 0, slot.semaphore, VK_NULL_HANDLE, &frame->image_index);
    if (result == VK_NOT_READY) {
        constexpr uint64_t acquire_timeout_ns = 1'000'000'000;
        auto* counter = counters_ != nullptr ? &counters_->acquires : nullptr;
        const auto start =
            counter != nullptr ? gpu::wait_counter::clock::now() : gpu::wait_counter::clock::time_point{};
        result = api.vkAcquireNextImageKHR(handle, generation->handle, acquire_timeout_ns, slot.semaphore,
                                           VK_NULL_HANDLE, &frame->image_index);
        if (counter != nullptr)
            counter->record(start);
    }
    if (result == VK_NOT_READY || result == VK_TIMEOUT)
        return;
    if (result != VK_SUBOPTIMAL_KHR)
        queue_check(result, {"vkAcquireNextImageKHR", "Could not acquire a swapchain image"});

    std::lock_guard state(mutex);
    frames.next_acquire = (frames.next_acquire + 1) % generation->acquires.size();
    frame->sequence = ++frames.sequence;
    ++frames.acquisitions;
    frames.current = std::move(target);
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

void device::present_window_frame() {
    require_window_call_idle();
    const owner_call presenting{window_frames_.owner_call_active};
    auto& frames = window_frames_;
    if (abandoned_acquire_)
        gpu::refuse(KHAOZ_ERROR_FAULTED, KHAOZ_GPU_REASON_WINDOW_FRAME_UNAVAILABLE,
                    "The window frame was abandoned for teardown", frames.framebuffer_token);
    if (frames.terminal_failure != VK_SUCCESS)
        queue_check(frames.terminal_failure, {"vkQueuePresentKHR", "The window frame could not be presented"});

    std::unique_lock queue(submission_gate);
    std::unique_lock state(mutex);
    const auto target = frames.current;
    const auto last_writer = frames.last_writer;
    state.unlock();
    if (target != nullptr && last_writer == 0)
        return;
    if (target != nullptr) {
        const auto& frame = *target->presentation;
        const auto& image = frame.generation->images[frame.image_index];
        const auto wait = semaphore_op(timeline_, last_writer);
        const auto signal = semaphore_op(image.rendered);
        auto submit = info<VkSubmitInfo2>(VK_STRUCTURE_TYPE_SUBMIT_INFO_2);
        submit.waitSemaphoreInfoCount = 1;
        submit.pWaitSemaphoreInfos = &wait;
        submit.signalSemaphoreInfoCount = 1;
        submit.pSignalSemaphoreInfos = &signal;
        const auto queued = api.vkQueueSubmit2(queue_, 1, &submit, VK_NULL_HANDLE);
        if (queued != VK_SUCCESS && queued != VK_ERROR_OUT_OF_HOST_MEMORY && queued != VK_ERROR_OUT_OF_DEVICE_MEMORY)
            publish_fault(queued);
        queue_check(queued, {"vkQueueSubmit2", "Could not signal the window presentation"});
        auto present = info<VkPresentInfoKHR>(VK_STRUCTURE_TYPE_PRESENT_INFO_KHR);
        present.waitSemaphoreCount = 1;
        present.pWaitSemaphores = &image.rendered;
        present.swapchainCount = 1;
        present.pSwapchains = &frame.generation->handle;
        present.pImageIndices = &frame.image_index;

        // Win32 presentation can reenter the host through its message pump.
        state.lock();
        frames.queue_present_active = true;
        frames.current.reset();
        frames.last_writer = 0;
        ++frames.sequence;
        state.unlock();
        queue.unlock();
        const auto result = api.vkQueuePresentKHR(present_queue_, &present);
        queue.lock();
        state.lock();
        frames.queue_present_active = false;
        if (result == VK_SUCCESS || result == VK_SUBOPTIMAL_KHR)
            ++frames.presents;
        else
            frames.terminal_failure = result;
        state.unlock();
        queue.unlock();
        if (result != VK_SUBOPTIMAL_KHR)
            queue_check(result, {"vkQueuePresentKHR", "Could not present the swapchain image"});
    } else {
        queue.unlock();
    }
    acquire_window_frame();
}

VkResult device::consume_unused_acquire() {
    const auto& target = window_frames_.current;
    if (target == nullptr || window_frames_.last_writer != 0)
        return VK_SUCCESS;
    const auto& frame = *target->presentation;
    auto& slot = frame.generation->acquires[frame.acquire_slot];
    if (abandoned_acquire_)
        return VK_SUCCESS;
    const auto wait = semaphore_op(slot.semaphore);
    auto submit = info<VkSubmitInfo2>(VK_STRUCTURE_TYPE_SUBMIT_INFO_2);
    submit.waitSemaphoreInfoCount = 1;
    submit.pWaitSemaphoreInfos = &wait;
    const auto result = api.vkQueueSubmit2(queue_, 1, &submit, VK_NULL_HANDLE);
    if (result == VK_SUCCESS)
        abandoned_acquire_ = true;
    return result;
}

} // namespace khaoz::vulkan

khaoz_status KHAOZ_CALL khaoz_gpu_device_read_presentation(khaoz_gpu_handle owner,
                                                           khaoz_gpu_presentation_snapshot* snapshot,
                                                           khaoz_gpu_refusal* refusal) {
    using namespace khaoz::gpu;
    return khaoz::vulkan::with_owner(owner, refusal, [&] {
        const auto backend = registry().get<backend_device>(0, owner, KHAOZ_GPU_KIND_DEVICE);
        static_cast<void>(descriptor(snapshot));
        if (backend->backend() != backend_kind::vulkan) {
            backend->require_call(owner);
            *snapshot = khaoz::vulkan::empty_snapshot();
            return;
        }
        const auto device = khaoz::vulkan::vulkan_device(backend);
        std::lock_guard state(device->mutex);
        device->require_live();
        *snapshot = device->presentation_snapshot();
    });
}
