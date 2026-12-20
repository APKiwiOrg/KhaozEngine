#include "backend_device.hpp"
#include "dispatch.hpp"
#include "validation_delivery.hpp"

namespace khaoz::gpu {

khaoz_gpu_framebuffer_info backend_device::describe_framebuffer(framebuffer_query query) {
    require_call(query.owner);
    refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, "Framebuffer description is unavailable",
           query.framebuffer);
}

} // namespace khaoz::gpu

// The device and framebuffer tokens occupy fixed positions in the C ABI.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_gpu_framebuffer_describe(khaoz_gpu_handle device, khaoz_gpu_handle framebuffer,
                                                       khaoz_gpu_framebuffer_info* info, khaoz_gpu_refusal* refusal) {
    using namespace khaoz::gpu;
    return call(refusal, [&] {
        validation_delivery::require_outside(device);
        const auto backend = registry().get<backend_device>(0, device, KHAOZ_GPU_KIND_DEVICE);
        static_cast<void>(descriptor(info, framebuffer));
        *info = backend->describe_framebuffer({.owner = device, .framebuffer = framebuffer});
    });
}
