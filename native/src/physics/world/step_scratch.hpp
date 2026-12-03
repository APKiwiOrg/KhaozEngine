#pragma once

#include "solver_allocator.hpp"

#include <Jolt/Core/TempAllocator.h>

#include <atomic>

namespace khaoz::physics {

class StepScratch final : public JPH::TempAllocator {
  public:
    StepScratch(uint32_t capacity, StepArenaMemory arena) noexcept;
    ~StepScratch() override;
    void* Allocate(JPH::uint size) override;
    void Free(void* address, JPH::uint size) override;
    bool exceeded() const noexcept { return exceeded_.load(std::memory_order_relaxed); }

  private:
    StepArenaMemory arena_;
    std::size_t capacity_;
    std::size_t used_ = 0;
    JPH::TempAllocatorMalloc fallback_;
    std::atomic<bool> exceeded_ = false;
};

} // namespace khaoz::physics
