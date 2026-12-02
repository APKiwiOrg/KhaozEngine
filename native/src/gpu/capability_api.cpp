#include "backend_device.hpp"
#include "dispatch.hpp"
#include "validation_delivery.hpp"

namespace khaoz::gpu {

khaoz_gpu_device_info_v3 backend_device::describe_capabilities(khaoz_gpu_handle owner) {
    require_call(owner);
    refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, "Device capability description is unavailable",
           owner);
}

} // namespace khaoz::gpu

khaoz_status KHAOZ_CALL khaoz_gpu_device_describe_v3(khaoz_gpu_handle owner, khaoz_gpu_device_info_v3* input,
                                                     khaoz_gpu_refusal* refusal) {
    using namespace khaoz::gpu;
    return call(refusal, [&] {
        validation_delivery::require_outside(owner);
        const auto backend = registry().get<backend_device>(0, owner, KHAOZ_GPU_KIND_DEVICE);
        static_cast<void>(descriptor(input));
        *input = backend->describe_capabilities(owner);
    });
}
