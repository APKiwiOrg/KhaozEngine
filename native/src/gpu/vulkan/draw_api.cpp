#include "dispatch.hpp"
#include "gpu/legacy_vulkan.hpp"
#include "resource_set_bind.hpp"

using namespace khaoz::gpu;
using namespace khaoz::vulkan;

// The C ABI validates the kinds and owner of the fixed-width handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status khaoz::vulkan::legacy::commands_set_pipeline(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                          khaoz_gpu_handle pipeline, khaoz_gpu_refusal* refusal) {
    return with_commands({owner, commands}, refusal, [&](auto& device, auto&) {
        const auto work = require_live_recording(device, {owner, commands});
        work->set_pipeline(registry().get<graphics_pipeline>(owner, pipeline, KHAOZ_GPU_KIND_GRAPHICS_PIPELINE));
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
    return with_commands({owner, commands}, refusal, [&](auto& device, auto&) {
        const auto list = commands_for(owner, commands);
        std::shared_ptr<resource_set> set;
        if (set_id != 0)
            set = registry().get<resource_set>(owner, set_id, KHAOZ_GPU_KIND_RESOURCE_SET);
        require_set_bind(set.get(), {set_id, slot, dynamic_offset});
        device.require_live();
        if (list->active != nullptr && !list->sealed)
            list->active->set_graphics_resource_set(slot, set, dynamic_offset);
    });
}

// The C ABI validates the kinds and owner of the fixed-width handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status khaoz::vulkan::legacy::commands_set_scissor(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                         const khaoz_gpu_scissor_desc* rect,
                                                         khaoz_gpu_refusal* refusal) {
    return with_commands({owner, commands}, refusal, [&](auto& device, auto&) {
        const auto work = require_live_recording(device, {owner, commands});
        work->set_scissor(descriptor(rect));
    });
}

// The C ABI validates the kinds and owner of the fixed-width handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status khaoz::vulkan::legacy::commands_set_full_scissor(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                              khaoz_gpu_refusal* refusal) {
    return with_commands({owner, commands}, refusal,
                         [&](auto& device, auto&) {
                             require_live_recording(device, {owner, commands})->set_full_scissor();
                         });
}

// The C ABI validates the kinds and owner of the fixed-width handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status khaoz::vulkan::legacy::commands_draw(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                  const khaoz_gpu_draw_desc* draw, khaoz_gpu_refusal* refusal) {
    return with_commands({owner, commands}, refusal, [&](auto& device, auto&) {
        const auto work = require_live_recording(device, {owner, commands});
        work->draw(descriptor(draw));
    });
}
