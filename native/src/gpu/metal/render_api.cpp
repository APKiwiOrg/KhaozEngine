#include "api.hpp"
#include "legacy.hpp"

using namespace khaoz::gpu;
using namespace khaoz::metal;

namespace {

template <class F>
khaoz_status with_render(khaoz_gpu_handle owner, khaoz_gpu_handle commands, khaoz_gpu_refusal* refusal, F body) {
    return with_device(owner, refusal, [&](auto& device) {
        const auto list = list_for(owner, commands);
        auto& work = list->require_recording(commands);
        body(device, work);
    });
}

struct geometry_requirements {
    uint32_t usage;
    uint32_t alignment;
};

geometry_binding geometry(khaoz_gpu_handle owner, khaoz_gpu_handle handle, uint32_t offset,
                          geometry_requirements required) {
    auto buffer = buffer_for(owner, handle);
    if ((buffer->usage & required.usage) == 0) {
        khaoz_gpu_refusal details{};
        details.reason = abi_u32(KHAOZ_GPU_REASON_GEOMETRY_BUFFER_USAGE);
        details.subject = handle;
        details.invalid_value = buffer->usage;
        details.required_usage = required.usage;
        throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The Metal geometry buffer is missing its usage"};
    }
    if (offset >= buffer->logical_size || offset % required.alignment != 0) {
        khaoz_gpu_refusal details{};
        details.reason = abi_u32(KHAOZ_GPU_REASON_GEOMETRY_OFFSET);
        details.subject = handle;
        details.invalid_value = offset;
        throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The Metal geometry buffer offset is invalid"};
    }
    return {handle, std::move(buffer), offset};
}

} // namespace

// The C ABI fixes the order of opaque handles and offsets.
// NOLINTBEGIN(bugprone-easily-swappable-parameters)
khaoz_status khaoz::metal::legacy::commands_set_framebuffer(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                            khaoz_gpu_handle id,
                                                            const khaoz_gpu_attachment_store_desc* stores,
                                                            khaoz_gpu_refusal* refusal) {
    return with_render(owner, commands, refusal, [&](auto& device, auto& work) {
        const auto target = registry().get<framebuffer>(owner, id, KHAOZ_GPU_KIND_FRAMEBUFFER);
        const auto intent = stores == nullptr ? khaoz_gpu_attachment_store_desc{} : descriptor(stores);
        work.render.pass.bind(work, device.presentation_target(work, id, target), intent);
    });
}

khaoz_status khaoz::metal::legacy::commands_clear_color(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                        const khaoz_gpu_color_clear_desc* clear,
                                                        khaoz_gpu_refusal* refusal) {
    return with_render(owner, commands, refusal, [&](auto& device, auto& work) {
        const auto& request = descriptor(clear);
        if (work.render.pass.needs_drawable()) {
            work.render.pass.require_color_index(request.index);
            device.prepare_drawable_write(work);
        }
        work.render.pass.clear_color(request);
        work.encoded = true;
    });
}

khaoz_status khaoz::metal::legacy::commands_clear_depth(khaoz_gpu_handle owner, khaoz_gpu_handle commands, float depth,
                                                        khaoz_gpu_refusal* refusal) {
    return with_render(owner, commands, refusal, [&](auto&, auto& work) {
        work.render.pass.clear_depth(depth);
        work.encoded = true;
    });
}

khaoz_status khaoz::metal::legacy::commands_set_pipeline(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                         khaoz_gpu_handle id, khaoz_gpu_refusal* refusal) {
    return with_render(owner, commands, refusal, [&](auto&, auto& work) {
        work.render.bind_pipeline(registry().get<graphics_pipeline>(owner, id, KHAOZ_GPU_KIND_GRAPHICS_PIPELINE));
    });
}

khaoz_status khaoz::metal::legacy::commands_set_graphics_resource_set(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                                      khaoz_gpu_handle id, uint32_t slot,
                                                                      uint32_t offset, khaoz_gpu_refusal* refusal) {
    return with_render(owner, commands, refusal, [&](auto& device, auto& work) {
        work.render.bind_set(slot, {id == 0 ? nullptr : set_for(owner, id), offset},
                             {.index = work.segment, .alignment = device.uniform_alignment()});
    });
}

khaoz_status khaoz::metal::legacy::commands_set_vertex_buffer(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                              khaoz_gpu_handle id, uint32_t slot, uint32_t offset,
                                                              khaoz_gpu_refusal* refusal) {
    return with_render(owner, commands, refusal, [&](auto&, auto& work) {
        work.render.bind_vertex(
            slot, geometry(owner, id, offset, {.usage = abi_u32(KHAOZ_GPU_BUFFER_VERTEX), .alignment = 4}));
    });
}

khaoz_status khaoz::metal::legacy::commands_set_index_buffer(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                             khaoz_gpu_handle id, uint32_t format, uint32_t offset,
                                                             khaoz_gpu_refusal* refusal) {
    return with_render(owner, commands, refusal, [&](auto&, auto& work) {
        if (format > abi_u32(KHAOZ_GPU_INDEX_UINT32))
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INDEX_FORMAT, "Unknown Metal index element format",
                   id);
        const auto width = format == abi_u32(KHAOZ_GPU_INDEX_UINT16) ? 2u : 4u;
        work.render.bind_index(
            {geometry(owner, id, offset, {.usage = abi_u32(KHAOZ_GPU_BUFFER_INDEX), .alignment = width}), width});
    });
}

khaoz_status khaoz::metal::legacy::commands_set_scissor(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                        const khaoz_gpu_scissor_desc* rect,
                                                        khaoz_gpu_refusal* refusal) {
    return with_render(owner, commands, refusal,
                       [&](auto&, auto& work) { work.render.pass.set_scissor(descriptor(rect)); });
}

khaoz_status khaoz::metal::legacy::commands_set_full_scissor(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                             khaoz_gpu_refusal* refusal) {
    return with_render(owner, commands, refusal, [&](auto&, auto& work) { work.render.pass.full_scissor(); });
}

khaoz_status khaoz::metal::legacy::commands_draw(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                 const khaoz_gpu_draw_desc* draw, khaoz_gpu_refusal* refusal) {
    return with_render(owner, commands, refusal,
                       [&](auto& device, auto& work) { work.render.draw(device, work, descriptor(draw)); });
}

khaoz_status khaoz::metal::legacy::commands_draw_indexed(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                         const khaoz_gpu_draw_indexed_desc* draw,
                                                         khaoz_gpu_refusal* refusal) {
    return with_render(owner, commands, refusal,
                       [&](auto& device, auto& work) { work.render.draw_indexed(device, work, descriptor(draw)); });
}
// NOLINTEND(bugprone-easily-swappable-parameters)
