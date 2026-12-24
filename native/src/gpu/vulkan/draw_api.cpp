#include "dispatch.hpp"
#include "gpu/legacy_vulkan.hpp"
#include "resource_set_bind.hpp"

using namespace khaoz::gpu;
using namespace khaoz::vulkan;

// The C ABI validates the kinds and owner of the fixed-width handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status khaoz::vulkan::legacy::commands_set_pipeline(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                          khaoz_gpu_handle pipeline, khaoz_gpu_refusal* refusal) {
    const handle_request<graphics_pipeline> bound{owner, pipeline, KHAOZ_GPU_KIND_GRAPHICS_PIPELINE};
    return with_list({owner, commands}, bound, refusal, [&](command_list& list, auto target) {
        require_live_recording(list, {owner, commands}).set_pipeline(target());
    });
}

// The C ABI validates the kinds and owner of the fixed-width handles.
// NOLINTBEGIN(bugprone-easily-swappable-parameters)
khaoz_status khaoz::vulkan::legacy::commands_set_graphics_resource_set(khaoz_gpu_handle owner,
                                                                       khaoz_gpu_handle commands,
                                                                       khaoz_gpu_handle set_id, uint32_t slot,
                                                                       uint32_t dynamic_offset,
                                                                       khaoz_gpu_refusal* refusal) {
    // NOLINTEND(bugprone-easily-swappable-parameters)
    const handle_request<resource_set> bound{owner, set_id, KHAOZ_GPU_KIND_RESOURCE_SET};
    return with_list({owner, commands}, bound, refusal, [&](command_list& list, auto target) {
        const auto set = set_id == 0 ? std::shared_ptr<resource_set>{} : target();
        require_set_bind(set.get(), {set_id, slot, dynamic_offset});
        require_not_lost(owner);
        if (list.active != nullptr && !list.sealed)
            list.active->set_graphics_resource_set(slot, set, dynamic_offset);
    });
}

// The C ABI validates the kinds and owner of the fixed-width handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status khaoz::vulkan::legacy::commands_set_scissor(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                         const khaoz_gpu_scissor_desc* rect,
                                                         khaoz_gpu_refusal* refusal) {
    return with_commands({owner, commands}, refusal, [&](auto&, auto&) {
        const auto work = require_live_recording({owner, commands});
        work->set_scissor(descriptor(rect));
    });
}

// The C ABI validates the kinds and owner of the fixed-width handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status khaoz::vulkan::legacy::commands_set_full_scissor(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                              khaoz_gpu_refusal* refusal) {
    return with_commands({owner, commands}, refusal,
                         [&](auto&, auto&) { require_live_recording({owner, commands})->set_full_scissor(); });
}

// The C ABI validates the kinds and owner of the fixed-width handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status khaoz::vulkan::legacy::commands_draw(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                  const khaoz_gpu_draw_desc* draw, khaoz_gpu_refusal* refusal) {
    return with_list({owner, commands}, refusal, [&](command_list& list) {
        require_live_recording(list, {owner, commands}).draw(descriptor(draw));
    });
}
