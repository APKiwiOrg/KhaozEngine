#include "dispatch.hpp"

namespace khaoz::vulkan {

void device::frame_boundary(khaoz_gpu_handle owner) {
    require_outside_validation(owner);
    const deliver_validation_on_exit delivery{*this, true};
    const active_operation active{*this};
    require_open();
    if (is_lost())
        return;

    try {
        require_live();
        const auto cutoff = poll();
        if (!is_lost()) {
            retire_recordings(cutoff);
            descriptors.retry_pending();
        }
    } catch (const gpu::refusal_error& error) {
        if (error.details.driver_result != VK_ERROR_DEVICE_LOST)
            throw;
    }
}

} // namespace khaoz::vulkan
