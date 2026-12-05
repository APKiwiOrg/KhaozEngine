#include "api.hpp"

namespace khaoz::metal {
namespace {
using namespace gpu;

template <class Body> auto active_compute(device& device, khaoz_gpu_handle owner, Body body) {
    const device_activity::lease active(device.activity());
    if (!active)
        refuse(KHAOZ_ERROR_STALE_HANDLE, KHAOZ_GPU_REASON_STALE, "The Metal device is closing", owner);
    const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
    device.route().require_live();
    return body();
}

} // namespace

khaoz_gpu_handle device::create_compute_pipeline(khaoz_gpu_handle owner, const gpu::compute_pipeline_request& request) {
    return active_compute(*this, owner, [&] {
        auto pipeline = std::make_shared<compute_pipeline>(adapter(), owner, request);
        route().require_live();
        return registry().add(owner, KHAOZ_GPU_KIND_COMPUTE_PIPELINE, std::move(pipeline));
    });
}

// The C ABI fixes the order of owner, commands and pipeline handles.
// NOLINTBEGIN(bugprone-easily-swappable-parameters)
void device::set_compute_pipeline(khaoz_gpu_handle owner, khaoz_gpu_handle commands, khaoz_gpu_handle pipeline) {
    active_compute(*this, owner, [&] {
        const auto list = list_for(owner, commands);
        auto& work = list->require_recording(commands);
        work.compute.bind_pipeline(registry().get<compute_pipeline>(owner, pipeline, KHAOZ_GPU_KIND_COMPUTE_PIPELINE));
    });
}

void device::set_compute_resource_set(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                      const gpu::resource_set_binding& binding) {
    active_compute(*this, owner, [&] {
        const auto list = list_for(owner, commands);
        auto& work = list->require_recording(commands);
        work.compute.bind_set(binding.slot,
                              {binding.set == 0 ? nullptr : set_for(owner, binding.set), binding.dynamic_offset});
    });
}

gpu::dispatch_groups device::compute_dispatch_limits(khaoz_gpu_handle owner, khaoz_gpu_handle commands) {
    return active_compute(*this, owner, [&] {
        const auto list = list_for(owner, commands);
        list->require_recording(commands).compute.require_pipeline();
        return dispatch_groups{UINT32_MAX, UINT32_MAX, UINT32_MAX};
    });
}

void device::dispatch_compute(khaoz_gpu_handle owner, khaoz_gpu_handle commands, const gpu::dispatch_groups& groups) {
    active_compute(*this, owner, [&] {
        const auto list = list_for(owner, commands);
        auto& work = list->require_recording(commands);
        work.compute.dispatch(*this, work, groups);
    });
}
// NOLINTEND(bugprone-easily-swappable-parameters)

} // namespace khaoz::metal
