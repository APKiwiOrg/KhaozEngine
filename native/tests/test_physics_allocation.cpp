#include "khaoz/khaoz_shapes.h"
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
thread_local bool measure_allocations = false;
thread_local size_t allocated_bytes = 0;

void* allocate(size_t size) {
    if (measure_allocations)
        allocated_bytes += size;
    return size == fail_size ? nullptr : platform.allocate(size);
}

void* reallocate(void* block, size_t old_size, size_t new_size) {
    if (measure_allocations)
        allocated_bytes += new_size;
    return new_size == fail_size ? nullptr : platform.reallocate(block, old_size, new_size);
}

void* aligned_allocate(size_t size, size_t alignment) {
    if (measure_allocations)
        allocated_bytes += size;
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

// Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2126
int dense_static_query(khaoz_world_desc desc) {
    constexpr uint32_t body_count = 768;
    constexpr khaoz_quat identity{0, 0, 0, 1};
    desc.body_capacity = body_count;
    khaoz_token world = 0;
    if (khaoz_physics_world_create(&desc, &world) != KHAOZ_OK)
        return EXIT_FAILURE;

    const khaoz_shape_leaf_desc leaf{KHAOZ_SHAPE_BOX, 0, 0, 0, 0, {{}, identity}, {0.25f, 0.25f, 0.25f}};
    const khaoz_shape_desc shape{&leaf, nullptr, nullptr, 1, 0, 0};
    khaoz_installed_shape installed{};
    for (uint32_t id = 1; id <= body_count; ++id) {
        const khaoz_body_install body{id, {{float(id), 0, 0}, identity}, KHAOZ_MOBILITY_STATIC, id == 1 ? 1u : 2u, 1, 0,
                                      0};
        khaoz_operation_error error{};
        if (khaoz_physics_install_shape(world, &shape, &body, &installed, &error) != KHAOZ_OK) {
            khaoz_physics_world_destroy(world);
            return EXIT_FAILURE;
        }
    }

    const khaoz_selection selection{nullptr, installed.generation, 0, KHAOZ_MOBILITY_STATIC, 1};
    const khaoz_query sweep{
        KHAOZ_QUERY_CAPSULE_SWEEP, 0, {{}, identity}, {1, 0, 0}, float(body_count + 1), 0.25f, 0.5f};
    khaoz_query_result hit{};
    khaoz_counts counts{};
    measure_allocations = true;
    const auto status = khaoz_physics_query(world, &selection, &sweep, 1, &hit, 1, &counts);
    measure_allocations = false;
    const auto destroyed = khaoz_physics_world_destroy(world);
    if (status != KHAOZ_OK || counts.written != 1 || hit.logical_id != 1 || destroyed != KHAOZ_OK) {
        std::fputs("The dense static sweep did not return its selected body.\n", stderr);
        return EXIT_FAILURE;
    }
    if (allocated_bytes != 0) {
        std::fprintf(stderr, "Dense static sweep allocated %zu solver bytes.\n", allocated_bytes);
        return EXIT_FAILURE;
    }
    return EXIT_SUCCESS;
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
    if (mode == "dense-static-query")
        return dense_static_query(desc);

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
