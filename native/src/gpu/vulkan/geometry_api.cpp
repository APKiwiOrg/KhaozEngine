#include "dispatch.hpp"
#include "gpu/legacy_vulkan.hpp"

namespace {

using namespace khaoz::gpu;
using namespace khaoz::vulkan;

[[noreturn]] void binding_argument(khaoz_gpu_reason reason, uint32_t value, const char* message) {
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(reason);
    details.invalid_value = value;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, message};
}

void require_usage(const buffer& resource, khaoz_gpu_buffer_usage usage) {
    if ((resource.usage & abi_u32(usage)) != 0)
        return;
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(KHAOZ_GPU_REASON_GEOMETRY_BUFFER_USAGE);
    details.invalid_value = resource.usage;
    details.required_usage = abi_u32(usage);
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The geometry buffer lacks the required usage"};
}

} // namespace

// The C ABI validates fixed-width handles and offsets by role.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status khaoz::vulkan::legacy::commands_set_vertex_buffer(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                               khaoz_gpu_handle id, uint32_t slot, uint32_t offset,
                                                               khaoz_gpu_refusal* refusal) {
    return with_commands({owner, commands}, refusal, [&](auto& device, auto&) {
        const auto list = commands_for(owner, commands);
        const auto resource = buffer_for(owner, id);
        require_usage(*resource, KHAOZ_GPU_BUFFER_VERTEX);
        if (slot >= portable_vertex_slots) {
            khaoz_gpu_refusal details{};
            details.reason = abi_u32(KHAOZ_GPU_REASON_VERTEX_SLOT);
            details.invalid_value = slot;
            details.limit = portable_vertex_slots - 1;
            throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The vertex slot exceeds the portable range"};
        }
        if (offset >= resource->size || offset % vertex_component_bytes != 0)
            binding_argument(KHAOZ_GPU_REASON_GEOMETRY_OFFSET, offset, "The vertex offset is invalid for the buffer");
        device.require_live();
        if (list->active != nullptr && !list->sealed)
            list->active->set_vertex_buffer(slot, resource, offset);
    });
}

// The C ABI validates fixed-width handles and offsets by role.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status khaoz::vulkan::legacy::commands_set_index_buffer(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                              khaoz_gpu_handle id, uint32_t format, uint32_t offset,
                                                              khaoz_gpu_refusal* refusal) {
    return with_commands({owner, commands}, refusal, [&](auto& device, auto&) {
        const auto list = commands_for(owner, commands);
        const auto resource = buffer_for(owner, id);
        require_usage(*resource, KHAOZ_GPU_BUFFER_INDEX);
        if (format > abi_u32(KHAOZ_GPU_INDEX_UINT32))
            binding_argument(KHAOZ_GPU_REASON_INDEX_FORMAT, format, "The index format is unknown");
        const auto type = format == abi_u32(KHAOZ_GPU_INDEX_UINT16) ? VK_INDEX_TYPE_UINT16 : VK_INDEX_TYPE_UINT32;
        if (offset >= resource->size || offset % index_width(type) != 0)
            binding_argument(KHAOZ_GPU_REASON_GEOMETRY_OFFSET, offset, "The index offset is invalid for the buffer");
        device.require_live();
        if (list->active != nullptr && !list->sealed)
            list->active->set_index_buffer(resource, type, offset);
    });
}

// The C ABI validates the kind and owner of each fixed-width handle.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status khaoz::vulkan::legacy::commands_draw_indexed(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                          const khaoz_gpu_draw_indexed_desc* draw,
                                                          khaoz_gpu_refusal* refusal) {
    return with_commands({owner, commands}, refusal, [&](auto& device, auto&) {
        const auto work = require_live_recording(device, {owner, commands});
        work->draw_indexed(descriptor(draw));
    });
}
