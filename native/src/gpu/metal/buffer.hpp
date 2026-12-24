#pragma once

#include "gpu/dispatch.hpp"
#include "gpu/memory_ledger.hpp"

#include <Metal/Metal.hpp>
#include <array>
#include <atomic>
#include <cstddef>
#include <limits>
#include <memory>
#include <optional>
#include <vector>

namespace khaoz::metal {

inline constexpr uint32_t max_segments = 16;
inline constexpr uint64_t round_up(uint64_t size, uint64_t alignment) noexcept {
    return (size + alignment - 1) & ~(alignment - 1);
}

struct byte_range {
    uint64_t offset;
    uint64_t length;
    uint64_t stride{};
    uint32_t rows{1};

    uint64_t end() const noexcept { return offset + length + (rows - 1) * stride; }
};

struct mapping {
    uint32_t mode;
    byte_range window;
};

struct buffer {
    buffer(MTL::Device& device, const khaoz_gpu_buffer_desc& request, uint32_t segments);
    ~buffer();

    uint32_t logical_size;
    uint32_t usage;
    uint32_t stride;
    bool staging;
    NS::SharedPtr<MTL::Buffer> storage;
    std::byte* contents{};
    std::optional<mapping> map;
    uint64_t map_generation{};

    std::atomic_size_t readbacks{};
    std::optional<byte_range> host_write;
    std::vector<const byte_range*> texture_writes;
    gpu::memory_lease memory;
};

struct buffer_use {
    khaoz_gpu_handle id;
    std::shared_ptr<buffer> target;
    byte_range window;
};

struct map_request {
    khaoz_gpu_handle id;
    uint32_t mode;
};

struct buffer_address {
    khaoz_gpu_handle id;
    uint32_t offset;
};

bool overlaps(byte_range left, byte_range right) noexcept;
inline bool covers(byte_range outer, byte_range inner) noexcept {
    return inner.offset >= outer.offset && inner.end() <= outer.end();
}
void require_map_closed(std::optional<uint32_t> existing, map_request requested);
void require_gpu_access(const buffer_use& use);
void require_aligned(buffer_address address);
NS::SharedPtr<MTL::Buffer> allocate_shared(MTL::Device& device, uint64_t length);

} // namespace khaoz::metal
