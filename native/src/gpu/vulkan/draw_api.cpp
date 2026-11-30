#include "dispatch.hpp"
#include "resource_set.hpp"

using namespace khaoz::gpu;
using namespace khaoz::vulkan;

// The C ABI validates the kinds and owner of the fixed-width handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_gpu_commands_set_pipeline(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                        khaoz_gpu_handle pipeline, khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto&, auto&) {
        const auto work = require_recording(owner, commands);
        work->set_pipeline(registry().get<graphics_pipeline>(owner, pipeline, KHAOZ_GPU_KIND_GRAPHICS_PIPELINE));
    });
}

// The C ABI validates the kinds and owner of the fixed-width handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_gpu_commands_set_graphics_resource_set(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                                     khaoz_gpu_handle set_id, uint32_t slot,
                                                                     uint32_t dynamic_offset,
                                                                     khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto&, auto&) {
        const auto list = commands_for(owner, commands);
        std::shared_ptr<resource_set> set;
        if (set_id != 0)
            set = registry().get<resource_set>(owner, set_id, KHAOZ_GPU_KIND_RESOURCE_SET);
        const auto dynamic_count = set == nullptr ? 0u : set->layout->dynamic_uniform_count();
        if (dynamic_offset != 0 && dynamic_count > 1)
            refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, "A set supports one dynamic uniform");
        if (set != nullptr && dynamic_offset != 0 && dynamic_count == 0) {
            khaoz_gpu_refusal details{};
            details.reason = abi_u32(KHAOZ_GPU_REASON_DRAW_DYNAMIC_ELEMENT);
            details.binding = slot;
            details.invalid_value = dynamic_offset;
            throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The set declares no dynamic offset"};
        }
        if (slot >= graphics_draw_state::set_slots) {
            khaoz_gpu_refusal details{};
            details.reason = abi_u32(KHAOZ_GPU_REASON_DRAW_SET_SLOT);
            details.invalid_value = slot;
            throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The resource set slot is out of range"};
        }
        if (list->active != nullptr && !list->sealed)
            list->active->set_graphics_resource_set(slot, set, dynamic_offset);
    });
}

// The C ABI validates the kinds and owner of the fixed-width handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_gpu_commands_set_scissor(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                       const khaoz_gpu_scissor_desc* rect, khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto&, auto&) {
        const auto work = require_recording(owner, commands);
        work->set_scissor(descriptor(rect));
    });
}

// The C ABI validates the kinds and owner of the fixed-width handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_gpu_commands_set_full_scissor(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                            khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto&, auto&) { require_recording(owner, commands)->set_full_scissor(); });
}

// The C ABI validates the kinds and owner of the fixed-width handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_gpu_commands_draw(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                const khaoz_gpu_draw_desc* draw, khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto&, auto&) {
        const auto work = require_recording(owner, commands);
        work->draw(descriptor(draw));
    });
}
