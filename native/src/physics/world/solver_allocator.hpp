#pragma once

#include <Jolt/Jolt.h>

#include <cstddef>
#include <memory>

namespace khaoz::physics {

struct SolverAllocationFunctions {
    JPH::AllocateFunction allocate = nullptr;
    JPH::ReallocateFunction reallocate = nullptr;
    JPH::AlignedAllocateFunction aligned_allocate = nullptr;
};

using StepArenaMemory = std::unique_ptr<std::byte, JPH::AlignedFreeFunction>;

void install_solver_allocator(SolverAllocationFunctions overrides = {});
StepArenaMemory try_allocate_step_arena(uint32_t capacity);

} // namespace khaoz::physics
