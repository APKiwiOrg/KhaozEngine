#include "dispatch.hpp"

#include <limits>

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
    if (is_lost())
        return;

    try {
        require_live();
        if (window_frames_.framebuffer_token != 0)
            present_window_frame();
        query_completion(submitted_.load());
        if (!is_lost()) {
            advance_uniform_frame();
            if (window_frames_.framebuffer_token != 0 && counters_ != nullptr)
                counters_->begin_frame();
            retire_recordings(completed());
            descriptors.retry_pending();
        }
    } catch (const gpu::refusal_error& error) {
        if (error.details.driver_result != VK_ERROR_DEVICE_LOST)
            throw;
    }
}

} // namespace khaoz::vulkan
