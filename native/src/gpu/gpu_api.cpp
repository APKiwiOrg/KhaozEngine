#include "dispatch.hpp"

using namespace khaoz::gpu;

khaoz_status KHAOZ_CALL khaoz_gpu_device_create(const khaoz_gpu_device_desc* desc, khaoz_gpu_handle* id,
                                                khaoz_gpu_refusal* refusal) {
    return call(refusal, [&] {
        output(id) = 0;
        const auto& request = descriptor(desc);
        if (request.validation > 1) {
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "Validation must be zero or one");
        }
        auto device = std::make_unique<khaoz::vulkan::device>();
        device->open(request);
        *id = registry().add_device(std::move(device));
    });
}

khaoz_status KHAOZ_CALL khaoz_gpu_device_describe(khaoz_gpu_handle id, khaoz_gpu_device_info* info,
                                                  khaoz_gpu_refusal* refusal) {
    return call(refusal, [&] { output(info) = registry().device(id).describe(); });
}

khaoz_status KHAOZ_CALL khaoz_gpu_device_wait(khaoz_gpu_handle id, uint64_t timeout_ns, uint32_t* completed,
                                              khaoz_gpu_refusal* refusal) {
    return call(refusal, [&] {
        output(completed) = 0;
        *completed = registry().device(id).wait(timeout_ns);
    });
}

khaoz_status KHAOZ_CALL khaoz_gpu_device_destroy(khaoz_gpu_handle id, khaoz_gpu_refusal* refusal) {
    return call(refusal, [&] { registry().remove_device(id); });
}

khaoz_status KHAOZ_CALL khaoz_gpu_resource_destroy(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                                   khaoz_gpu_refusal* refusal) {
    return call(refusal, [&] {
        registry().device(owner);
        registry().remove(owner, id);
    });
}
