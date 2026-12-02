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

namespace {

bool fetch_fits(const vertex_stream& stream, uint32_t available, uint64_t last) {
    return stream.attribute_end <= available &&
           (stream.stride == 0 || last <= (available - stream.attribute_end) / stream.stride);
}

[[noreturn]] void geometry_refusal(khaoz_gpu_reason reason, uint32_t slot, const char* message) {
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(reason);
    details.binding = slot;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, message};
}

} // namespace

void recording::require_geometry(const geometry_draw& draw, const khaoz_gpu_draw_indexed_desc* indexed) const {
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
    for (const auto& stream : draw_.pipeline->outputs.vertex_streams) {
        const auto& binding = geometry_.vertices[stream.slot];
        if (binding.resource == nullptr)
            geometry_refusal(KHAOZ_GPU_REASON_DRAW_VERTEX_NOT_BOUND, stream.slot, "The draw requires a vertex buffer");
        if (draw.vertex_count == 0 || draw.instance_count == 0)
            continue;
        const auto last = stream.per_instance  ? uint64_t{draw.first_instance} + draw.instance_count - 1
                          : indexed == nullptr ? uint64_t{draw.first_vertex} + draw.vertex_count - 1
                                               : 0;
        if (!fetch_fits(stream, binding.resource->size - binding.offset, last))
            geometry_refusal(KHAOZ_GPU_REASON_VERTEX_FETCH_RANGE, stream.slot,
                             "The draw exceeds the bound vertex stream");
    }
}

void recording::flush_geometry() {
    std::array<VkBuffer, portable_vertex_slots> handles{};
    std::array<VkDeviceSize, portable_vertex_slots> offsets{};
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
