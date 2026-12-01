#include "khaoz/khaoz_world.h"
#include "physics/world/solver_allocator.hpp"

#include <cstdio>
#include <cstdlib>
#include <string_view>
#include <thread>

#ifndef _WIN32
#include <pthread.h>
#endif

namespace {

constexpr uint32_t scratch_limit = 256u * 1024u * 1024u;
khaoz::physics::SolverAllocationFunctions platform;
size_t fail_size = 0;

void* allocate(size_t size) { return size == fail_size ? nullptr : platform.allocate(size); }

void* reallocate(void* block, size_t old_size, size_t new_size) {
    return new_size == fail_size ? nullptr : platform.reallocate(block, old_size, new_size);
}

void* aligned_allocate(size_t size, size_t alignment) {
    return size == fail_size ? nullptr : platform.aligned_allocate(size, alignment);
}

int scratch_admission(khaoz_world_desc desc) {
    fail_size = scratch_limit;
    desc.scratch_capacity = scratch_limit;
    khaoz_token token = 42;
    const auto status = khaoz_physics_world_create(&desc, &token);
    if (status != KHAOZ_ERROR_OUT_OF_MEMORY || token != 0) {
        if (status == KHAOZ_OK)
            khaoz_physics_world_destroy(token);
        std::fprintf(stderr, "Expected scratch allocation refusal with no world, got status %d and token %s\n", status,
                     token == 0 ? "zero" : "nonzero");
        return EXIT_FAILURE;
    }

    desc.scratch_capacity = scratch_limit + 1;
    fail_size = desc.scratch_capacity;
    token = 42;
    const auto over_limit = khaoz_physics_world_create(&desc, &token);
    if (over_limit == KHAOZ_OK)
        khaoz_physics_world_destroy(token);
    if (over_limit != KHAOZ_ERROR_INVALID_ARGUMENT || token != 0) {
        std::fprintf(stderr, "Expected scratch ceiling refusal with no world, got status %d and token %s\n", over_limit,
                     token == 0 ? "zero" : "nonzero");
        return EXIT_FAILURE;
    }

    desc.scratch_capacity = 4096;
    if (khaoz_physics_world_create(&desc, &token) != KHAOZ_OK || token == 0)
        return EXIT_FAILURE;
    return khaoz_physics_world_destroy(token) == KHAOZ_OK ? EXIT_SUCCESS : EXIT_FAILURE;
}

void attempt_allocation(std::string_view mode) {
#ifndef _WIN32
    if (mode == "deferred-cancel") {
        int previous_type = 0;
        if (::pthread_setcanceltype(PTHREAD_CANCEL_DEFERRED, &previous_type) != 0 ||
            ::pthread_cancel(::pthread_self()) != 0) {
            std::fputs("Allocation probe: could not queue deferred cancellation\n", stderr);
            std::_Exit(EXIT_FAILURE);
        }
    }
#endif
    if (mode == "reallocate") {
        void* old = JPH::Allocate(32);
        void* result = JPH::Reallocate(old, 32, fail_size);
        JPH::Free(result ? result : old);
    } else if (mode == "aligned") {
        JPH::AlignedFree(JPH::AlignedAllocate(fail_size, 32));
    } else {
        JPH::Free(JPH::Allocate(fail_size));
    }
}

} // namespace

int main(int argc, char** argv) {
    if (argc != 2)
        return EXIT_FAILURE;
    JPH::RegisterDefaultAllocator();
    platform = {JPH::Allocate, JPH::Reallocate, JPH::AlignedAllocate};
    khaoz::physics::install_solver_allocator({allocate, reallocate, aligned_allocate});

    const khaoz_world_desc desc{sizeof(khaoz_world_desc), KHAOZ_NATIVE_ABI_VERSION, {}, 16, 64, 64, 4096,
                                KHAOZ_WORKER_SINGLE};
    const std::string_view mode(argv[1]);
    if (mode == "scratch")
        return scratch_admission(desc);

    khaoz_token token = 0;
    if (khaoz_physics_world_create(&desc, &token) != KHAOZ_OK || token == 0)
        return EXIT_FAILURE;
#ifdef _WIN32
    constexpr bool cancellation_probe = false;
#else
    const bool cancellation_probe = mode == "deferred-cancel";
#endif
    if (!cancellation_probe && mode != "allocate" && mode != "reallocate" && mode != "aligned")
        return EXIT_FAILURE;
    fail_size = 73;
    if (mode == "allocate") {
        attempt_allocation(mode);
    } else {
        std::thread worker(attempt_allocation, mode);
        worker.join();
    }
    return khaoz_physics_world_destroy(token) == KHAOZ_OK ? EXIT_SUCCESS : EXIT_FAILURE;
}
