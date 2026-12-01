#include "solver_allocator.hpp"

#include <cstdlib>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>

#include <intrin.h>
#else
#include <pthread.h>
#include <unistd.h>
#endif

namespace khaoz::physics {
namespace {

constinit SolverAllocationFunctions platform;
constexpr char allocation_diagnostic[] = "KhaozEngine physics: Jolt allocation failed\n";

#ifndef _WIN32
// These addresses bind the imports before the failure path can need them.
constinit auto* const volatile set_cancellation_state = &::pthread_setcancelstate;
constinit auto* const volatile write_stderr = &::write;
constinit auto* const volatile exit_immediately = &::_exit;
#endif

[[noreturn]] void fail_solver_allocation() noexcept {
#ifdef _WIN32
    DWORD written = 0;
    (void)::WriteFile(::GetStdHandle(STD_ERROR_HANDLE), allocation_diagnostic,
                      static_cast<DWORD>(sizeof(allocation_diagnostic) - 1), &written, nullptr);
    (void)::TerminateProcess(::GetCurrentProcess(), EXIT_FAILURE);
    __fastfail(FAST_FAIL_FATAL_APP_EXIT);
#else
    // The diagnostic write is a cancellation point.
    int previous_state = 0;
    (void)set_cancellation_state(PTHREAD_CANCEL_DISABLE, &previous_state);
    (void)write_stderr(STDERR_FILENO, allocation_diagnostic, sizeof(allocation_diagnostic) - 1);
    exit_immediately(EXIT_FAILURE);
    __builtin_unreachable();
#endif
}

void* require_allocation(void* block) noexcept {
    if (!block)
        fail_solver_allocation();
    return block;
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

StepArenaMemory try_allocate_step_arena(uint32_t capacity) {
    install_solver_allocator();
    auto* block = static_cast<std::byte*>(platform.aligned_allocate(capacity, JPH_RVECTOR_ALIGNMENT));
    return StepArenaMemory(block, JPH::AlignedFree);
}

} // namespace khaoz::physics
