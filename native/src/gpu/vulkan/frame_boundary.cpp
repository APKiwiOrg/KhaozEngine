#include "dispatch.hpp"

namespace khaoz::vulkan {

void device::frame_boundary(khaoz_gpu_handle) {
    const deliver_validation_on_exit delivery{*this, true};
    const active_operation active{*this};
    require_open();
    if (is_lost())
        return;

    try {
        require_live();
        query_completion(submitted_.load());
        if (!is_lost()) {
            uniforms.begin_frame();
            retire_recordings(completed());
            descriptors.retry_pending();
        }
    } catch (const gpu::refusal_error& error) {
        if (error.details.driver_result != VK_ERROR_DEVICE_LOST)
            throw;
    }
}

} // namespace khaoz::vulkan
