#include "backend_device.hpp"
#include "device_loss.hpp"
#include "dispatch.hpp"
#include "validation_delivery.hpp"

khaoz_status KHAOZ_CALL khaoz_gpu_device_read_loss(khaoz_gpu_handle owner, khaoz_gpu_device_loss* output_record,
                                                   khaoz_gpu_refusal* refusal) {
    using namespace khaoz::gpu;
    return call(refusal, [&] {
        validation_delivery::require_outside(owner);
        static_cast<void>(descriptor(output_record));
        const auto backend = registry().get<backend_device>(0, owner, KHAOZ_GPU_KIND_DEVICE);
        khaoz_gpu_device_loss result{};
        result.size = sizeof(result);
        result.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        if (const auto loss = registry().loss(owner)) {
            result.lost = 1;
            result.driver_result = loss->result;
            result.driver_call = loss->call;
            backend->describe_loss(result);
        }
        *output_record = result;
    });
}
