#include "khaoz/khaoz_shapes.h"
#include "physics/shapes/mesh_ray_seams.hpp"
#include "physics/world/solver_allocator.hpp"

#include <cstdio>
#include <cstdlib>
#include <string_view>
#include <thread>
#include <vector>

#ifndef _WIN32
#include <pthread.h>
#endif

namespace {

constexpr uint32_t scratch_limit = 256u * 1024u * 1024u;
khaoz::physics::SolverAllocationFunctions platform;
size_t fail_size = 0;
thread_local bool measure_allocations = false;
thread_local size_t allocated_bytes = 0;
thread_local size_t heap_allocations = 0;
thread_local size_t heap_bytes = 0;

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

// Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2453
struct FlatGround {
    uint32_t cells;
    size_t unused_points = 0;
};

struct HeapUse {
    size_t allocations;
    size_t bytes;
};

HeapUse seam_heap(FlatGround ground) {
    const auto cells = ground.cells;
    const size_t row = size_t(cells) + 1;
    std::vector<khaoz_vec3> points;
    points.reserve(row * row);
    for (uint32_t z = 0; z <= cells; ++z)
        for (uint32_t x = 0; x <= cells; ++x)
            points.push_back({float(x), 0, float(z)});
    points.resize(points.size() + ground.unused_points);
    std::vector<uint32_t> indices;
    indices.reserve(size_t(cells) * cells * 6);
    for (uint32_t z = 0; z < cells; ++z)
        for (uint32_t x = 0; x < cells; ++x) {
            const uint32_t corner = z * (cells + 1) + x, next = corner + cells + 1;
            indices.insert(indices.end(), {corner, corner + 1, next, corner + 1, next + 1, next});
        }
    std::vector<khaoz_geometry_triangle> triangles(indices.size() / 3);
    for (uint32_t feature = 0; feature < triangles.size(); ++feature)
        triangles[feature].feature_id = feature;

    khaoz::physics::MeshRaySeams seams;
    const HeapUse before{heap_allocations, heap_bytes};
    seams.prepare(triangles, points, indices);
    return {heap_allocations - before.allocations, heap_bytes - before.bytes};
}

int mesh_seams() {
    const auto small = seam_heap({4}), large = seam_heap({32}), sparse = seam_heap({4, 4096});
    if (small.allocations == 0 || large.allocations != small.allocations) {
        std::fprintf(stderr, "Seams took %zu heap allocations for 32 triangles and %zu for 2048.\n", small.allocations,
                     large.allocations);
        return EXIT_FAILURE;
    }
    if (sparse.bytes != small.bytes) {
        std::fprintf(stderr, "Seams took %zu heap bytes, and %zu with 4096 unused points.\n", small.bytes,
                     sparse.bytes);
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

void* operator new(size_t size) {
    ++heap_allocations;
    heap_bytes += size;
    void* block = std::malloc(size == 0 ? 1 : size);
    if (!block)
        std::abort();
    return block;
}

void operator delete(void* block) noexcept { std::free(block); }
void operator delete(void* block, size_t) noexcept { std::free(block); }

int main(int argc, char** argv) try {
    if (argc != 2)
        return EXIT_FAILURE;
    JPH::RegisterDefaultAllocator();
    platform = {JPH::Allocate, JPH::Reallocate, JPH::AlignedAllocate};
    khaoz::physics::install_solver_allocator({allocate, reallocate, aligned_allocate});

    const khaoz_world_desc desc{sizeof(khaoz_world_desc), khaoz_native_abi_version(), {}, 16, 64, 64, 4096,
                                KHAOZ_WORKER_SINGLE};
    const std::string_view mode(argv[1]);
    if (mode == "scratch")
        return scratch_admission(desc);
    if (mode == "dense-static-query")
        return dense_static_query(desc);
    if (mode == "mesh-seams")
        return mesh_seams();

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
} catch (...) {
    return EXIT_FAILURE;
}
