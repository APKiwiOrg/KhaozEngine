#include "solver_allocator.hpp"

#include <Jolt/Core/TempAllocator.h>

#include <cstdio>
#include <cstdlib>
#include <new>
#include <utility>

namespace khaoz::physics {
namespace {

SolverAllocationFunctions platform;
thread_local bool constructing_arena = false;

class ArenaAllocationScope {
  public:
    ArenaAllocationScope() = default;
    ~ArenaAllocationScope() { constructing_arena = previous_; }

    ArenaAllocationScope(const ArenaAllocationScope&) = delete;
    ArenaAllocationScope& operator=(const ArenaAllocationScope&) = delete;

  private:
    bool previous_ = std::exchange(constructing_arena, true);
};

void* require_allocation(void* block) {
    if (block)
        return block;
    if (constructing_arena)
        throw std::bad_alloc();

    std::fputs("KhaozEngine physics: Jolt allocation failed\n", stderr);
    std::fflush(stderr);
    std::_Exit(EXIT_FAILURE);
}

void* allocate(size_t size) { return require_allocation(platform.allocate(size)); }

void* reallocate(void* block, size_t old_size, size_t new_size) {
    return require_allocation(platform.reallocate(block, old_size, new_size));
}

void* aligned_allocate(size_t size, size_t alignment) {
    return require_allocation(platform.aligned_allocate(size, alignment));
}

} // namespace

void install_solver_allocator(SolverAllocationFunctions overrides) {
    static const bool installed = [overrides] {
        JPH::RegisterDefaultAllocator();
        platform = {overrides.allocate ? overrides.allocate : JPH::Allocate,
                    overrides.reallocate ? overrides.reallocate : JPH::Reallocate,
                    overrides.aligned_allocate ? overrides.aligned_allocate : JPH::AlignedAllocate};
        JPH::Allocate = allocate;
        JPH::Reallocate = reallocate;
        JPH::AlignedAllocate = aligned_allocate;
        return true;
    }();
    (void)installed;
}

JPH::TempAllocatorImpl make_step_arena(uint32_t capacity) {
    // The arena constructor performs its one allocation before any solver work.
    const ArenaAllocationScope scope;
    return JPH::TempAllocatorImpl(capacity);
}

} // namespace khaoz::physics
