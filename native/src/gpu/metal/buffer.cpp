#include "buffer.hpp"

#include <algorithm>

namespace khaoz::metal {
namespace {

uint32_t uniform_stride(const khaoz_gpu_buffer_desc& request, uint32_t segments) {
    if ((request.usage & gpu::abi_u32(KHAOZ_GPU_BUFFER_UNIFORM)) == 0)
        return 0;
    const auto stride = round_up(request.size_bytes, 256);
    if (stride > std::numeric_limits<uint32_t>::max() / segments)
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_RANGE, "The Metal uniform allocation is too large");
    return static_cast<uint32_t>(stride);
}

} // namespace

NS::SharedPtr<MTL::Buffer> allocate_shared(MTL::Device& device, uint64_t length) {
    auto storage = NS::TransferPtr(device.newBuffer(length, MTL::ResourceStorageModeShared));
    if (!storage)
        gpu::refuse_driver(KHAOZ_ERROR_OUT_OF_MEMORY, KHAOZ_GPU_REASON_DRIVER,
                           "Could not allocate a Shared Metal buffer", 0, "newBufferWithLength");
    return storage;
}

buffer::buffer(MTL::Device& device, const khaoz_gpu_buffer_desc& request, uint32_t segments)
    : logical_size(request.size_bytes), usage(request.usage), stride(uniform_stride(request, segments)),
      staging((request.usage & gpu::abi_u32(KHAOZ_GPU_BUFFER_STAGING)) != 0 && stride == 0),
      storage(allocate_shared(device, stride == 0 ? round_up(logical_size, 4) : uint64_t{stride} * segments)),
      contents(static_cast<std::byte*>(storage->contents())) {
    if (contents == nullptr)
        gpu::refuse_driver(KHAOZ_ERROR_INTERNAL, KHAOZ_GPU_REASON_DRIVER, "A Shared Metal buffer has no CPU address", 0,
                           "MTLBuffer.contents");
}

buffer::~buffer() {
    const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
    storage.reset();
}

namespace {

bool advance_rows(byte_range& range, uint64_t next) noexcept {
    if (range.rows <= 1)
        return false;
    const auto skip = (next - range.offset - range.length) / range.stride + 1;
    if (skip >= range.rows)
        return false;
    range.offset += skip * range.stride;
    range.rows -= static_cast<uint32_t>(skip);
    return true;
}

} // namespace

bool overlaps(byte_range left, byte_range right) noexcept {
    if (left.length == 0 || right.length == 0 || left.offset >= right.end() || right.offset >= left.end())
        return false;
    if (left.rows > 1 && right.rows > 1 && left.stride == right.stride) {
        if (left.offset > right.offset)
            std::swap(left, right);
        if (left.offset + left.length <= right.offset && !advance_rows(left, right.offset))
            return false;
        return left.offset < right.offset + right.length;
    }
    while (true) {
        if (left.offset + left.length <= right.offset) {
            if (!advance_rows(left, right.offset))
                return false;
        } else if (right.offset + right.length <= left.offset) {
            if (!advance_rows(right, left.offset))
                return false;
        } else {
            return true;
        }
    }
}

void require_map_closed(std::optional<uint32_t> existing, map_request requested) {
    if (!existing)
        return;
    khaoz_gpu_refusal details{};
    details.reason = gpu::abi_u32(KHAOZ_GPU_REASON_ALREADY_MAPPED);
    details.subject = requested.id;
    details.existing_map_mode = *existing;
    details.requested_map_mode = requested.mode;
    throw gpu::refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The Metal buffer is already mapped"};
}

void require_gpu_access(const buffer_use& use) {
    const auto& map = use.target->map;
    const bool writing =
        std::ranges::any_of(use.target->texture_writes, [&](const auto* row) { return overlaps(use.window, *row); });
    if ((!map || !overlaps(use.window, map->window)) && use.target->readbacks.load() == 0 && !writing)
        return;
    khaoz_gpu_refusal details{};
    details.reason = gpu::abi_u32(KHAOZ_GPU_REASON_USED_WHILE_MAPPED);
    details.subject = use.id;
    details.existing_map_mode = map ? map->mode : gpu::abi_u32(writing ? KHAOZ_GPU_MAP_WRITE : KHAOZ_GPU_MAP_READ);
    throw gpu::refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The Metal buffer is in CPU use"};
}

void require_aligned(buffer_address address) {
    if (address.offset % 4 != 0)
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_ALIGNMENT, "The Metal copy offset is unaligned",
                    address.id);
}

} // namespace khaoz::metal
