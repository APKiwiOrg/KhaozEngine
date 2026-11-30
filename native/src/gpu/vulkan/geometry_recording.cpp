#include "device.hpp"

namespace khaoz::vulkan {

using namespace khaoz::gpu;

void recording::set_vertex_buffer(uint32_t slot, const std::shared_ptr<buffer>& resource, uint32_t offset) {
    auto& binding = geometry_.vertices[slot];
    if (binding.resource == resource && binding.offset == offset)
        return;

    buffers.insert(resource);
    binding = {resource, offset, true};
}

void recording::set_index_buffer(const std::shared_ptr<buffer>& resource, VkIndexType format, uint32_t offset) {
    auto& binding = geometry_.index;
    if (binding.resource == resource && binding.offset == offset && geometry_.index_format == format)
        return;

    buffers.insert(resource);
    binding = {resource, offset, true};
    geometry_.index_format = format;
}

void recording::require_geometry(const khaoz_gpu_draw_indexed_desc* indexed) const {
    if (indexed != nullptr) {
        const auto& index = geometry_.index;
        if (index.resource == nullptr)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_DRAW_INDEX_NOT_BOUND,
                   "The indexed draw requires an index buffer");

        const auto available = index.resource->size - index.offset;
        const auto bytes =
            (uint64_t{indexed->first_index} + indexed->index_count) * index_width(geometry_.index_format);
        if (bytes > available) {
            khaoz_gpu_refusal details{};
            details.reason = abi_u32(KHAOZ_GPU_REASON_DRAW_INDEX_RANGE);
            details.binding = indexed->first_index;
            details.invalid_value = indexed->index_count;
            details.limit = available;
            throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The indexed draw exceeds the bound buffer"};
        }
    }
    for (const auto slot : draw_.pipeline->outputs.vertex_slots) {
        if (slot < geometry_.vertices.size() && geometry_.vertices[slot].resource != nullptr)
            continue;
        khaoz_gpu_refusal details{};
        details.reason = abi_u32(KHAOZ_GPU_REASON_DRAW_VERTEX_NOT_BOUND);
        details.binding = slot;
        throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The draw requires a vertex buffer"};
    }
}

void recording::flush_geometry() {
    std::array<VkBuffer, geometry_bindings::vertex_slots> handles{};
    std::array<VkDeviceSize, geometry_bindings::vertex_slots> offsets{};
    uint32_t slot{};
    while (slot < geometry_.vertices.size()) {
        if (!geometry_.vertices[slot].dirty) {
            ++slot;
            continue;
        }

        const auto first = slot;
        do {
            auto& binding = geometry_.vertices[slot];
            handles[slot - first] = binding.resource->handle;
            offsets[slot - first] = binding.offset;
            binding.dirty = false;
            ++slot;
        } while (slot < geometry_.vertices.size() && geometry_.vertices[slot].dirty);

        owner_.api.vkCmdBindVertexBuffers(commands, first, slot - first, handles.data(), offsets.data());
    }

    auto& index = geometry_.index;
    if (index.dirty) {
        owner_.api.vkCmdBindIndexBuffer(commands, index.resource->handle, index.offset, geometry_.index_format);
        index.dirty = false;
    }
}

} // namespace khaoz::vulkan
