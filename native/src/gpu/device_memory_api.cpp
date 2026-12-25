#include "backend_device.hpp"
#include "dispatch.hpp"
#include "validation_delivery.hpp"

khaoz_status KHAOZ_CALL khaoz_gpu_device_read_memory(khaoz_gpu_handle owner, khaoz_gpu_device_memory* memory,
                                                     khaoz_gpu_refusal* refusal) {
    using namespace khaoz::gpu;
    return call(refusal, [&] {
        validation_delivery::require_outside(owner);
        static_cast<void>(descriptor(memory));
        const auto backend = registry().get<backend_device>(0, owner, KHAOZ_GPU_KIND_DEVICE);
        auto result = backend->memory()->read();
        backend->read_native_memory(owner, result);
        *memory = result;
    });
}
