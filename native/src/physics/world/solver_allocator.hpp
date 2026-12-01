#pragma once

#include <Jolt/Jolt.h>

namespace JPH {
class TempAllocatorImpl;
}

namespace khaoz::physics {

struct SolverAllocationFunctions {
    JPH::AllocateFunction allocate = nullptr;
    JPH::ReallocateFunction reallocate = nullptr;
    JPH::AlignedAllocateFunction aligned_allocate = nullptr;
};

void install_solver_allocator(SolverAllocationFunctions overrides = {});
JPH::TempAllocatorImpl make_step_arena(uint32_t capacity);

} // namespace khaoz::physics
