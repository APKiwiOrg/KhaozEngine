#include "dispatch.hpp"

#include <limits>
#include <utility>

namespace khaoz::vulkan {

void device::advance_uniform_frame() {
    for (;;) {
        require_live();
        const auto cutoff = uniforms.try_begin_frame(completed());
        if (cutoff == 0)
            return;
        query_completion(cutoff);
        wait_for_timeline({cutoff, std::numeric_limits<uint64_t>::max()},
                          counters_ != nullptr ? &counters_->stalls : nullptr);
    }
}

void device::frame_boundary(khaoz_gpu_handle) {
    const deliver_validation_on_exit delivery{*this, true};
    const active_operation active{*this};
    require_open();
    gpu::require_not_lost(token_);

    translate_device_loss(*this, [&] {
        require_live();
        if (window_frames_.framebuffer_token != 0)
            present_window_frame();
        query_completion(submitted_.load());
        advance_uniform_frame();
        if (window_frames_.framebuffer_token != 0 && counters_ != nullptr)
            counters_->begin_frame();
        retire_recordings(completed());
        descriptors.retry_pending();
        gpu::require_not_lost(token_);
    });
}

std::optional<khaoz_gpu_refusal> device::take_surface_loss() noexcept {
    const auto* call = std::exchange(window_frames_.unreported_surface_loss, nullptr);
    if (call == nullptr)
        return std::nullopt;
    khaoz_gpu_refusal record{};
    record.reason = KHAOZ_GPU_REASON_WINDOW_SURFACE_LOST;
    record.subject = token_;
    record.actual_kind = window_kind_;
    record.driver_result = VK_ERROR_SURFACE_LOST_KHR;
    record.driver_call = call;
    return record;
}

} // namespace khaoz::vulkan
