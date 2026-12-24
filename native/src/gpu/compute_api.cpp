#include "backend_device.hpp"
#include "device_loss.hpp"
#include "dispatch.hpp"

namespace khaoz::gpu {

namespace {
[[noreturn]] void compute_unavailable(khaoz_gpu_handle subject) {
    refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, "Compute is unavailable", subject);
}

void require_group_counts(const dispatch_groups& groups, const dispatch_groups& limits) {
    for (uint32_t axis = 0; axis < groups.size(); ++axis) {
        if (groups[axis] <= limits[axis])
            continue;
        khaoz_gpu_refusal details{};
        details.reason = abi_u32(KHAOZ_GPU_REASON_DISPATCH_GROUP_COUNT);
        details.shader_stage = abi_u32(KHAOZ_GPU_SHADER_COMPUTE);
        details.binding = axis;
        details.invalid_value = groups[axis];
        details.limit = limits[axis];
        throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The dispatch group count exceeds the axis limit"};
    }
}
} // namespace

khaoz_gpu_handle backend_device::create_compute_pipeline(khaoz_gpu_handle owner, const compute_pipeline_request&) {
    require_call(owner);
    compute_unavailable(owner);
}

void backend_device::require_compute_recording(khaoz_gpu_handle owner, khaoz_gpu_handle) { require_call(owner); }

// The registry distinguishes each fixed-width handle by kind.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
void backend_device::set_compute_pipeline(khaoz_gpu_handle owner, khaoz_gpu_handle commands, khaoz_gpu_handle) {
    require_compute_recording(owner, commands);
    compute_unavailable(commands);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
void backend_device::set_compute_resource_set(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                              const resource_set_binding&) {
    require_call(owner);
    compute_unavailable(commands);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
dispatch_groups backend_device::compute_dispatch_limits(khaoz_gpu_handle owner, khaoz_gpu_handle commands) {
    require_compute_recording(owner, commands);
    compute_unavailable(commands);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
void backend_device::dispatch_compute(khaoz_gpu_handle owner, khaoz_gpu_handle commands, const dispatch_groups&) {
    require_compute_recording(owner, commands);
    compute_unavailable(commands);
}
} // namespace khaoz::gpu

using namespace khaoz::gpu;

khaoz_status KHAOZ_CALL khaoz_gpu_compute_pipeline_create(khaoz_gpu_handle owner,
                                                          const khaoz_gpu_compute_pipeline_desc* input,
                                                          khaoz_gpu_handle* pipeline, khaoz_gpu_refusal* refusal) {
    return call(refusal, [&] {
        const auto& desc = descriptor(input);
        auto& result = output(pipeline);
        const auto backend = backend_for(owner);
        registry().inspect(owner, desc.program, KHAOZ_GPU_KIND_COMPUTE_PROGRAM);
        require_data(desc.layouts, desc.layout_count);
        const std::span layouts{desc.layouts, desc.layout_count};
        for (const auto layout : layouts)
            registry().inspect(owner, layout, KHAOZ_GPU_KIND_RESOURCE_LAYOUT);
        result = backend->create_compute_pipeline(owner, {desc.program, layouts});
    });
}

// The registry distinguishes each fixed-width handle by kind.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_gpu_commands_set_compute_pipeline(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                                khaoz_gpu_handle pipeline, khaoz_gpu_refusal* refusal) {
    return call(refusal, [&] {
        const auto backend = backend_for(owner);
        registry().inspect(owner, commands, KHAOZ_GPU_KIND_COMMANDS);
        registry().inspect(owner, pipeline, KHAOZ_GPU_KIND_COMPUTE_PIPELINE);
        end_on_loss(owner, refusal, [&] { backend->set_compute_pipeline(owner, commands, pipeline); });
    });
}

// The registry checks handles and the slot and offset have distinct units.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_gpu_commands_set_compute_resource_set(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                                    khaoz_gpu_handle set, uint32_t slot,
                                                                    uint32_t dynamic_offset,
                                                                    khaoz_gpu_refusal* refusal) {
    return call(refusal, [&] {
        const auto backend = backend_for(owner);
        registry().inspect(owner, commands, KHAOZ_GPU_KIND_COMMANDS);
        if (set != 0)
            registry().inspect(owner, set, KHAOZ_GPU_KIND_RESOURCE_SET);
        end_on_loss(owner, refusal,
                    [&] { backend->set_compute_resource_set(owner, commands, {set, slot, dynamic_offset}); });
    });
}

// The registry distinguishes each fixed-width handle by kind.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_gpu_commands_dispatch(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                    const khaoz_gpu_dispatch_desc* input, khaoz_gpu_refusal* refusal) {
    return call(refusal, [&] {
        const auto& desc = descriptor(input);
        const auto backend = backend_for(owner);
        registry().inspect(owner, commands, KHAOZ_GPU_KIND_COMMANDS);
        const dispatch_groups groups{desc.group_count_x, desc.group_count_y, desc.group_count_z};
        end_on_loss(owner, refusal, [&] {
            require_group_counts(groups, backend->compute_dispatch_limits(owner, commands));
            backend->dispatch_compute(owner, commands, groups);
        });
    });
}
