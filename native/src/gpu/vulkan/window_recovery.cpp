#include "dispatch.hpp"
#include "swapchain_generation.hpp"
#include "texture.hpp"

#include <algorithm>
#include <utility>

namespace khaoz::vulkan {

void device::configure_window_frames(bool vsync) {
    if (!present_fences_.requested)
        return;
    const auto pixels = window_lease_->drawable();
    window_frames_.host_sequence = pixels.sequence;
    window_frames_.requested = {pixels, vsync};
    recreate_window_generation(window_frames_.requested, true);
}

void device::update_window_config(const khaoz_gpu_presentation_config& config) {
    auto& frames = window_frames_;
    if (frames.framebuffer_token == 0)
        return;
    const auto has_field = [&](khaoz_gpu_presentation_field field) {
        return (config.fields & gpu::abi_u32(field)) != 0;
    };
    if (has_field(KHAOZ_GPU_PRESENTATION_FIELD_EXTENT)) {
        auto& pixels = frames.requested.pixels;
        const bool available = config.width != 0 && config.height != 0;
        const bool restores = available && (!pixels.available || frames.generation == nullptr);
        const auto sequence = pixels.sequence + (restores ? 1u : 0u);
        pixels = {config.width, config.height, available, sequence};
    }
    if (has_field(KHAOZ_GPU_PRESENTATION_FIELD_VSYNC))
        frames.requested.vsync = config.vsync != 0;
    if (has_field(KHAOZ_GPU_PRESENTATION_FIELD_CAPTURE))
        frames.requested.capture = config.capture != 0;
}

void device::apply_window_result(VkResult result, driver_call call) {
    switch (result) {
    case VK_SUCCESS:
    case VK_NOT_READY:
    case VK_TIMEOUT:
        return;
    case VK_SUBOPTIMAL_KHR:
    case VK_ERROR_OUT_OF_DATE_KHR: {
        const std::lock_guard state(mutex);
        window_frames_.invalidated = true;
        window_frames_.driver_result = result;
        return;
    }
    case VK_ERROR_SURFACE_LOST_KHR: {
        const std::lock_guard state(mutex);
        window_frames_.surface_lost = true;
        window_frames_.unreported_surface_loss = call.name;
        window_frames_.driver_result = result;
        return;
    }
    default:
        queue_check(result, call);
    }
}

void device::recreate_window_generation(const window_options& options, bool initial) {
    const auto surface = surface_ ? surface_->get() : VK_NULL_HANDLE;
    if (surface == VK_NULL_HANDLE)
        gpu::refuse_window(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_WINDOW_SURFACE_UNAVAILABLE,
                           "The device has no window surface", {.kind = window_kind_});
    auto& frames = window_frames_;
    withdraw_window_generation();

    auto generation = std::make_shared<swapchain_generation>(*this);
    const auto previous = std::ranges::find_if(frames.retiring, [](const auto& item) { return !item->driver_retired; });
    auto* old = previous != frames.retiring.end() ? previous->get() : nullptr;
    try {
        generation->open(instance_api_, surface, options, frames.format, old);
    } catch (gpu::refusal_error& error) {
        const auto result = static_cast<VkResult>(error.details.driver_result);
        if (initial) {
            if (error.details.reason == KHAOZ_GPU_REASON_WINDOW_SURFACE_PROFILE)
                error.details.actual_kind = window_kind_;
            throw;
        }
        if (result == VK_ERROR_SURFACE_LOST_KHR || result == VK_ERROR_DEVICE_LOST) {
            apply_window_result(result, {error.details.driver_call, "Could not recreate the swapchain"});
            return;
        }
        const std::lock_guard state(mutex);
        if (generation->capture_supported)
            frames.capture_supported = *generation->capture_supported;
        frames.invalidated = true;
        frames.driver_result = result;
        return;
    }

    const std::lock_guard state(mutex);
    frames.applied = options;
    frames.format = generation->format;
    frames.capture_supported = generation->capture_supported.value_or(frames.capture_supported);
    frames.invalidated = options.pixels.available && generation->handle == VK_NULL_HANDLE;
    frames.driver_result = VK_SUCCESS;
    if (generation->handle != VK_NULL_HANDLE) {
        frames.generation = std::move(generation);
        frames.next_acquire = 0;
        ++frames.generation_id;
        ++frames.sequence;
    }
}

uint32_t device::require_window_format() const {
    if (!window_frames_.format)
        gpu::refuse_window(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_WINDOW_SURFACE_PROFILE,
                           "The window has no negotiated framebuffer format", {.kind = window_kind_});
    return *window_frames_.format;
}

void device::ensure_window_orphan() {
    auto& frames = window_frames_;
    if (frames.orphan != nullptr)
        return;

    khaoz_gpu_texture_desc desc{};
    desc.size = sizeof(desc);
    desc.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    desc.width = desc.height = desc.mip_levels = desc.array_layers = 1;
    desc.sample_count = window_sample_count;
    desc.format = require_window_format();
    desc.usage = KHAOZ_GPU_TEXTURE_RENDER_TARGET;
    const auto color = std::make_shared<texture>(*this, desc);
    auto orphan = std::make_shared<framebuffer>();
    orphan->extent = {desc.width, desc.height};
    orphan->sample_count = desc.sample_count;
    orphan->colors.push_back(color);

    std::unique_lock state(mutex);
    record_texture_setup(state, [&](auto& setup) { setup.initialize(color); });
    frames.orphan = std::move(orphan);
    ++frames.sequence;
}

VkResult device::discard_window_frame() {
    auto& frames = window_frames_;
    if (frames.current == nullptr)
        return VK_SUCCESS;
    const auto& frame = *frames.current->presentation;
    if (frames.last_writer == 0) {
        const auto semaphore = frame.generation->acquires[frame.acquire_slot].semaphore;
        const auto result = submit_window_sync(semaphore, 0);
        if (result != VK_SUCCESS)
            return result;
        frame.generation->graphics_through = submitted_.load();
    }
    frames.current.reset();
    frames.last_writer = 0;
    frames.present_signal_queued = false;
    ++frames.sequence;
    return VK_SUCCESS;
}

void device::withdraw_window_generation() {
    auto& frames = window_frames_;
    if (frames.generation == nullptr)
        return;
    frames.retiring.reserve(frames.retiring.size() + 1);
    const std::lock_guard queue(submission_gate);
    const std::lock_guard state(mutex);
    queue_check(discard_window_frame(), {"vkQueueSubmit2", "Could not consume an unused window acquire"});
    frames.retiring.push_back(std::move(frames.generation));
}

VkResult device::wait_for_present_queue() {
    // Only the window owner uses a separate present queue. A shared one is guarded by the submission gate.
    std::unique_lock queue(submission_gate, std::defer_lock);
    if (present_queue_ == queue_)
        queue.lock();
    return api.vkQueueWaitIdle(present_queue_);
}

void device::collect_window_generations() {
    auto& retiring = window_frames_.retiring;
    if (retiring.empty())
        return;
    query_completion(submitted_.load());
    retire_recordings(completed());
    for (auto item = retiring.begin(); item != retiring.end();) {
        if ((*item)->graphics_through <= completed()) {
            const auto result = (*item)->complete_presents(0);
            if (result != VK_TIMEOUT) {
                queue_check(result, {present_completion_call(), "Could not check a retired window present"});
                if (item->use_count() == 1) {
                    item = retiring.erase(item);
                    continue;
                }
            }
        }
        ++item;
    }
}

void device::refuse_window_close_allocation_failure() const {
    if (window_frames_.close_pending)
        refuse_window_close_retry(VK_SUCCESS, "detach_device");
}

void device::refuse_window_close_retry(VkResult result, const char* call) const {
    khaoz_gpu_refusal details{};
    details.reason = KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE;
    details.subject = token_;
    details.actual_kind = window_kind_;
    details.driver_result = result;
    details.driver_call = call;
    throw gpu::refusal_error{KHAOZ_ERROR_FAULTED, details, "Vulkan could not complete the close operation"};
}

void device::drain_for_close(uint64_t timeout_ns) {
    require_window_owner();
    const active_operation active{*this};
    gpu::require_unfaulted(token_);
    if (window_frames_.owner_call_active)
        refuse_window_close_retry(VK_NOT_READY, "window_call");
    uint64_t cutoff{};
    {
        const std::unique_lock queue(submission_gate, std::try_to_lock);
        if (!queue || !queue_available())
            refuse_window_close_retry(VK_NOT_READY, "submission_admission");
        const std::unique_lock state(mutex, std::try_to_lock);
        if (!state)
            refuse_window_close_retry(VK_NOT_READY, "submission_admission");
        require_live();
        cutoff = submitted_.load();
    }
    const auto* pending = wait_for_submitted({cutoff, std::min(timeout_ns, window_wait_ns)});
    gpu::require_unfaulted(token_);
    if (pending != nullptr)
        refuse_window_close_retry(VK_TIMEOUT, pending);
}

void device::close_window_frames() {
    const auto finish_loss = [&] {
        {
            const std::lock_guard queue(submission_gate);
        }
        const auto result = api.vkDeviceWaitIdle(handle);
        if (result != VK_SUCCESS && result != VK_ERROR_DEVICE_LOST)
            refuse_window_close_retry(result, "vkDeviceWaitIdle");
    };
    const auto accept = [&](VkResult result, const char* call) {
        if (result == VK_ERROR_DEVICE_LOST) {
            publish_fault(result, call);
            finish_loss();
            return false;
        }
        if (result != VK_SUCCESS)
            refuse_window_close_retry(result, call);
        return true;
    };
    if (is_lost()) {
        finish_loss();
        return;
    }
    const auto discarded = [&] {
        const std::lock_guard queue(submission_gate);
        const std::lock_guard state(mutex);
        if (fault() != VK_SUCCESS)
            return VK_SUCCESS;
        return discard_window_frame();
    }();
    if (!accept(discarded, "vkQueueSubmit2"))
        return;

    if (const auto prior_failure = fault(); prior_failure != VK_SUCCESS) {
        const auto result = api.vkDeviceWaitIdle(handle);
        if (result == VK_ERROR_DEVICE_LOST) {
            publish_fault(result, "vkDeviceWaitIdle");
            return;
        }
        if (result != VK_SUCCESS)
            refuse_window_close_retry(result, "vkDeviceWaitIdle");
        if (window_frames_.current != nullptr && window_frames_.last_writer == 0)
            refuse_window_close_retry(prior_failure, "vkQueueSubmit2");
        observe_completion(submitted_.load());
    }
    try {
        if (const auto* pending = wait_for_closing_submissions({submitted_.load(), window_wait_ns}))
            refuse_window_close_retry(VK_TIMEOUT, pending);
    } catch (const gpu::refusal_error& error) {
        if (error.details.reason == KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE)
            throw;
        if (!accept(static_cast<VkResult>(error.details.driver_result), error.details.driver_call))
            return;
        throw;
    }
    for (const auto& generation : window_frames_.retiring) {
        if (!accept(generation->complete_presents(window_wait_ns), present_completion_call()))
            return;
    }
    if (window_frames_.generation != nullptr)
        accept(window_frames_.generation->complete_presents(window_wait_ns), present_completion_call());
}

} // namespace khaoz::vulkan

khaoz_status KHAOZ_CALL khaoz_gpu_device_configure_presentation(khaoz_gpu_handle owner,
                                                                const khaoz_gpu_presentation_config* request,
                                                                khaoz_gpu_refusal* refusal) {
    using namespace khaoz::gpu;
    return khaoz::vulkan::with_owner(owner, refusal, [&] {
        const auto backend = registry().get<backend_device>(0, owner, KHAOZ_GPU_KIND_DEVICE);
        const auto& config = descriptor(request);
        constexpr auto extent = abi_u32(KHAOZ_GPU_PRESENTATION_FIELD_EXTENT);
        constexpr auto vsync = abi_u32(KHAOZ_GPU_PRESENTATION_FIELD_VSYNC);
        constexpr auto capture = abi_u32(KHAOZ_GPU_PRESENTATION_FIELD_CAPTURE);
        if (config.fields == 0 || (config.fields & ~(extent | vsync | capture)) != 0 ||
            ((config.fields & extent) == 0 && (config.width != 0 || config.height != 0)) ||
            config.vsync > ((config.fields & vsync) != 0 ? 1u : 0u) ||
            config.capture > ((config.fields & capture) != 0 ? 1u : 0u))
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "Invalid presentation fields");
        if (backend->backend() != backend_kind::vulkan) {
            backend->configure_presentation(owner, config);
            return;
        }
        const auto device = khaoz::vulkan::vulkan_device(backend);
        const std::lock_guard state(device->mutex);
        device->require_operational();
        device->update_window_config(config);
    });
}
