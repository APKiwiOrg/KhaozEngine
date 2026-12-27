#include "layer.hpp"

#include <algorithm>
#include <atomic>
#include <cstring>
#include <limits>
#include <new>

namespace khaoz::worlddata::tiles {
namespace {

constexpr auto relaxed = std::memory_order_relaxed;
constexpr std::size_t alignment = 16;

struct living_layers {
    std::atomic<std::size_t> buffers{0}, bytes{0}, holders{0};
};
constinit living_layers living;
constinit std::atomic<std::size_t> comparisons{0};

struct block_deleter {
    std::size_t bytes;

    void operator()(void* block) const noexcept {
        living.buffers.fetch_sub(1, relaxed);
        living.bytes.fetch_sub(bytes, relaxed);
        ::operator delete(block);
    }
};

std::size_t bytes_of(layer_shape shape) {
    if (shape.element_size != 1 && shape.element_size != 2)
        throw std::invalid_argument("A layer element has one or two bytes");
    if (shape.count > std::numeric_limits<std::size_t>::max() / shape.element_size)
        throw std::length_error("A layer has too many elements");
    return shape.element_size * shape.count;
}

void* zeroed_block(std::size_t bytes) {
    static_assert(__STDCPP_DEFAULT_NEW_ALIGNMENT__ >= alignment);
    // A block smaller than the alignment has no promise of it.
    void* block = ::operator new(std::max(bytes, alignment));
    std::memset(block, 0, bytes);
    living.buffers.fetch_add(1, relaxed);
    living.bytes.fetch_add(bytes, relaxed);
    return block;
}

} // namespace

layer_usage measure_layers() noexcept {
    return {living.buffers.load(relaxed), living.bytes.load(relaxed), living.holders.load(relaxed)};
}

std::size_t value_comparisons() noexcept { return comparisons.load(relaxed); }

void count_value_comparison() noexcept { comparisons.fetch_add(1, relaxed); }

// A shared_ptr that cannot allocate its count runs the deleter, so nothing is left behind.
layer_share::layer_share(void* block, std::size_t bytes) : block_(block, block_deleter{bytes}) {
    living.holders.fetch_add(1, relaxed);
}

layer_share::layer_share(const layer_share& other) noexcept : block_(other.block_) {
    living.holders.fetch_add(1, relaxed);
}

layer_share::~layer_share() { living.holders.fetch_sub(1, relaxed); }

layer_buffer::layer_buffer(layer_shape shape)
    : shape_(shape), block_(zeroed_block(bytes_of(shape))), share_(block_, bytes_of(shape)) {}

void layer_buffer::require_element(std::size_t size) const {
    if (size != shape_.element_size)
        throw std::invalid_argument("A layer needs a buffer with its own element size");
}

} // namespace khaoz::worlddata::tiles
