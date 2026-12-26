#include "backend_device.hpp"
#include "device_loss.hpp"
#include "dispatch.hpp"
#include "validation_delivery.hpp"

#if defined(__APPLE__)
#include "metal/device.hpp"
#endif

namespace khaoz::gpu {

void backend_device::frame_boundary(khaoz_gpu_handle owner) {
    require_call(owner);
    refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, "The frame boundary is unavailable", owner);
}

khaoz_gpu_presentation_snapshot backend_device::read_presentation(khaoz_gpu_handle owner) {
    require_call(owner);
    khaoz_gpu_presentation_snapshot snapshot{};
    snapshot.size = sizeof(snapshot);
    snapshot.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    return snapshot;
}

} // namespace khaoz::gpu

khaoz_status KHAOZ_CALL khaoz_gpu_device_frame_boundary(khaoz_gpu_handle owner, khaoz_gpu_refusal* refusal) {
    return khaoz::gpu::call(refusal, [&] {
        khaoz::gpu::validation_delivery::require_outside(owner);
        const auto backend = khaoz::gpu::registry().get<khaoz::gpu::backend_device>(0, owner, KHAOZ_GPU_KIND_DEVICE);
        if (khaoz::gpu::end_on_loss(owner, refusal, [&] { backend->frame_boundary(owner); }))
            return;
        if (const auto lost = backend->take_surface_loss(); lost && refusal != nullptr)
            *refusal = *lost;
    });
}

khaoz_status KHAOZ_CALL khaoz_gpu_device_frame_boundary_with_trace(khaoz_gpu_handle owner,
                                                                   const khaoz_gpu_trace_arm_desc* input,
                                                                   khaoz_gpu_refusal* refusal) {
    return khaoz::gpu::call(refusal, [&] {
        using namespace khaoz::gpu;
        validation_delivery::require_outside(owner);
        const auto& arm = descriptor(input, owner);
        if (arm.has_arm == nullptr || arm.take_arm == nullptr)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT,
                   "Both trace arm callbacks are required", owner);
        const auto backend = registry().get<backend_device>(0, owner, KHAOZ_GPU_KIND_DEVICE);
#if defined(__APPLE__)
        if (backend->legacy_route() == legacy_backend::metal_native) {
            const auto device = std::static_pointer_cast<khaoz::metal::device>(backend);
            end_on_loss(owner, refusal, [&] { device->frame_boundary_trace(owner, &arm); });
            return;
        }
#endif
        backend->require_call(owner);
        refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, "Only Cocoa Metal can trace a frame", owner);
    });
}
