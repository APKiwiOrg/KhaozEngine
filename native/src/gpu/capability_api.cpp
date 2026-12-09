#include "backend_device.hpp"
#include "dispatch.hpp"
#include "validation_delivery.hpp"

namespace khaoz::gpu {

template <class Description> auto require_described_device(khaoz_gpu_handle owner, const Description* description) {
    validation_delivery::require_outside(owner);
    auto device = registry().get<backend_device>(0, owner, KHAOZ_GPU_KIND_DEVICE);
    static_cast<void>(descriptor(description));
    return device;
}

khaoz_gpu_device_info_v3 backend_device::describe_capabilities(khaoz_gpu_handle owner) {
    require_call(owner);
    refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, "Device capability description is unavailable",
           owner);
}

} // namespace khaoz::gpu

khaoz_status KHAOZ_CALL khaoz_gpu_device_describe_v3(khaoz_gpu_handle owner, khaoz_gpu_device_info_v3* input,
                                                     khaoz_gpu_refusal* refusal) {
    using namespace khaoz::gpu;
    return call(refusal, [&] { *input = require_described_device(owner, input)->describe_capabilities(owner); });
}

khaoz_status KHAOZ_CALL khaoz_gpu_device_describe_v4(khaoz_gpu_handle owner, khaoz_gpu_device_info_v4* input,
                                                     khaoz_gpu_refusal* refusal) {
    using namespace khaoz::gpu;
    return call(refusal, [&] {
        const auto device = require_described_device(owner, input);
        const auto backend =
            device->backend() == backend_kind::metal ? KHAOZ_GPU_BACKEND_METAL : KHAOZ_GPU_BACKEND_VULKAN;
        const khaoz_gpu_device_info_v4 description{sizeof(description), KHAOZ_GPU_DESCRIPTOR_VERSION, abi_u32(backend),
                                                   0, device->describe_capabilities(owner)};
        *input = description;
    });
}
