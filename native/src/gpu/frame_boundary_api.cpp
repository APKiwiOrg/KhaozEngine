#include "backend_device.hpp"
#include "dispatch.hpp"

namespace khaoz::gpu {

void backend_device::frame_boundary(khaoz_gpu_handle owner) {
    require_call(owner);
    refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, "The frame boundary is unavailable", owner);
}

} // namespace khaoz::gpu

khaoz_status KHAOZ_CALL khaoz_gpu_device_frame_boundary(khaoz_gpu_handle owner, khaoz_gpu_refusal* refusal) {
    return khaoz::gpu::call(refusal, [&] {
        const auto backend = khaoz::gpu::registry().get<khaoz::gpu::backend_device>(0, owner, KHAOZ_GPU_KIND_DEVICE);
        backend->frame_boundary(owner);
    });
}
