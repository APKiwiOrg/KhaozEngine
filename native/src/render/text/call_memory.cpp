#include "call_memory.hpp"

#include <algorithm>
#include <limits>
#include <new>

namespace khaoz::render::text {
namespace {

constexpr size_t block_bytes = size_t{64} * 1024;
constexpr size_t alignment = alignof(std::max_align_t);

} // namespace

void* call_memory::allocate(size_t bytes) {
    if (bytes > std::numeric_limits<size_t>::max() - alignment)
        throw std::bad_alloc{};
    const size_t needed = (bytes + alignment - 1) / alignment * alignment;
    if (needed > left_) {
        const size_t size = std::max(needed, block_bytes);
        blocks_.reserve(blocks_.size() + 1);
        blocks_.push_back(std::make_unique_for_overwrite<std::byte[]>(size));
        free_ = blocks_.back().get();
        left_ = size;
    }
    std::byte* const result = free_;
    free_ += needed;
    left_ -= needed;
    return result;
}

} // namespace khaoz::render::text
