#include "khaoz/worlddata/tiles_read.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_walk_fixture.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <new>
#include <string_view>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace {
thread_local std::size_t scalar_allocations = 0;
} // namespace

void* operator new(std::size_t bytes) {
    ++scalar_allocations;
    // NOLINTNEXTLINE(cppcoreguidelines-avoid-malloc): Count C++ allocations in this test executable.
    if (void* memory = std::malloc(bytes == 0 ? 1 : bytes))
        return memory;
    throw std::bad_alloc();
}

void operator delete(void* memory) noexcept {
    // NOLINTNEXTLINE(cppcoreguidelines-avoid-malloc): Match this test executable's scalar allocation.
    std::free(memory);
}

void operator delete(void* memory, std::size_t) noexcept { ::operator delete(memory); }

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;

struct counted_read {
    khaoz_status status;
    std::size_t allocations;
    region_generations generations;
};

counted_read read_counted(const test::product_publication& world, region_coord region) {
    const version_lease snapshot(world.snapshot);
    const region_read_request request{region, 0, 255, world.context.expected_lineage, world.context.expected_binding};
    counted_read read{};
    region_read_refusal refusal{};
    const auto before = scalar_allocations;
    read.status = read_region_generations(snapshot, request, read.generations, refusal);
    read.allocations = scalar_allocations - before;
    return read;
}

/// Four hundred residents with two absent regions between each pair, so no ring holds more than its own.
test::product_input sparse_world() {
    std::vector<region_block> residents;
    for (std::int32_t rz = 0; rz < 60; rz += 3)
        for (std::int32_t rx = 0; rx < 60; rx += 3)
            residents.push_back(test::empty_region({rx, rz}));
    return test::catalog_world(std::move(residents),
                               {test::walk::walkable("post", {1, 1}, test::walk::slots{test::walk::deck(0.5F)})});
}

test::product_input world_with(void (*change)(test::product_input&)) {
    auto world = test::complete_world();
    change(world);
    return world;
}

} // namespace

TEST_CASE("GenerationsAllocateNothing" * doctest::test_suite("tiles_allocations")) {
    struct world_case {
        std::string_view name;
        test::product_input input;
        khaoz_status status;
    };
    const std::vector<world_case> worlds{
        {"small", test::complete_world(), KHAOZ_OK},
        {"sparse", sparse_world(), KHAOZ_OK},
        {"not near", world_with([](auto& world) { world.catalog->archetypes.front().size_x = 200; }), KHAOZ_OK},
        {"with a stray", world_with([](auto& world) { world.residents.front().objects.front()->x = 500; }), KHAOZ_OK},
        {"unreadable", world_with([](auto& world) { world.residents.front().objects.emplace_back(); }),
         KHAOZ_ERROR_INVALID_ARGUMENT},
    };
    for (const auto& row : worlds) {
        CAPTURE(row.name);
        test::product_document document;
        const auto world = document.publish(row.input);
        // The first read of a version also proves its facts.
        for (int pass = 0; pass < 2; ++pass)
            for (const auto region : {row.input.residents.front().coord, row.input.residents.back().coord}) {
                const auto read = read_counted(world, region);
                CHECK(read.allocations == 0);
                if (region == row.input.residents.front().coord)
                    CHECK(read.status == row.status);
                CHECK((read.generations.reach != 0) == (read.status == KHAOZ_OK));
            }
    }
}
