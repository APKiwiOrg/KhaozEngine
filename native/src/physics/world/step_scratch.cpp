#include "step_scratch.hpp"

#include <cstdlib>
#include <functional>
#include <utility>

namespace khaoz::physics {

StepScratch::StepScratch(uint32_t capacity, StepArenaMemory arena) noexcept
    : arena_(std::move(arena)), capacity_(capacity) {}

StepScratch::~StepScratch() { JPH_ASSERT(used_ == 0); }

void* StepScratch::Allocate(JPH::uint size) {
    if (size == 0)
        return nullptr;
    const auto aligned_size = JPH::AlignUp(std::size_t{size}, JPH_RVECTOR_ALIGNMENT);
    if (aligned_size > capacity_ - used_) {
        exceeded_.store(true, std::memory_order_relaxed);
        return fallback_.Allocate(size);
    }
    auto* address = arena_.get() + used_;
    used_ += aligned_size;
    return address;
}

void StepScratch::Free(void* address, JPH::uint size) {
    if (!address)
        return;
    const std::less<const void*> before;
    if (before(address, arena_.get()) || !before(address, arena_.get() + capacity_)) {
        fallback_.Free(address, size);
        return;
    }
    const auto aligned_size = JPH::AlignUp(std::size_t{size}, JPH_RVECTOR_ALIGNMENT);
    if (aligned_size > used_ || arena_.get() + (used_ - aligned_size) != address)
        std::abort();
    used_ -= aligned_size;
}

} // namespace khaoz::physics
