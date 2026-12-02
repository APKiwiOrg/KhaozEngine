#include "dispatch.hpp"
#include "resource_set_bind.hpp"

namespace khaoz::vulkan {

void device::require_compute_recording(khaoz_gpu_handle owner, khaoz_gpu_handle commands) {
    gpu::validation_delivery::require_outside(owner);
    std::lock_guard lock(mutex);
    require_live();
    require_recording(owner, commands);
}

void device::set_compute_resource_set(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                      const gpu::resource_set_binding& binding) {
    gpu::validation_delivery::require_outside(owner);
    std::lock_guard lock(mutex);
    require_live();
    commands_for(owner, commands);
    const auto set =
        binding.set == 0 ? nullptr : gpu::registry().get<resource_set>(owner, binding.set, KHAOZ_GPU_KIND_RESOURCE_SET);
    require_set_bind(set.get(), binding);
    gpu::refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, "Compute binding is unavailable", commands);
}
} // namespace khaoz::vulkan
