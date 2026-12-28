#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "map_trace_environment.hpp"
#include "worlddata/map/scene_metadata.hpp"
#include "worlddata/map/scene_shape_reach.hpp"

#include <doctest/doctest.h>

#include <chrono>
#include <cstddef>
#include <cstdint>
#include <iostream>
#include <memory>
#include <string_view>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
namespace allocations = khaoz::test;

std::variant<generation_files, refusal> open_cave() {
    constexpr std::string_view fixture = "fixtures/map/maps/cave/tiled";
    auto opened = open_map::from_folder(fixture);
    if (const auto* failed = std::get_if<refusal>(&opened))
        return *failed;
    return generation_files::open((*std::get_if<std::unique_ptr<open_map>>(&opened))->lease());
}

} // namespace

TEST_CASE("allocation failure discards scene metadata drafts and preserves the pinned pages" *
          doctest::test_suite("map_scene_allocations")) {
    const auto opened = open_cave();
    const auto* files = std::get_if<generation_files>(&opened);
    REQUIRE(files);
    scene_scan warm;
    REQUIRE(std::holds_alternative<scene_surface_metadata>(read_scene_surfaces(*files, warm)));
    const auto& entries = files->lease().picture().root->tiles();
    REQUIRE_FALSE(entries.empty());
    const map_tile_coord tile{entries.front().x, entries.front().z};
    REQUIRE(std::holds_alternative<tile_cell::content>(read_scene_tile(*files, tile, warm)));

    allocations::fail_each_allocation([] {},
                                      [&] {
                                          scene_scan scan;
                                          const auto result = read_scene_surfaces(*files, scan);
                                          const auto* error = std::get_if<scene_metadata_failure>(&result);
                                          return error && error->status == scene_metadata_status::out_of_memory;
                                      });
    allocations::fail_each_allocation([] {},
                                      [&] {
                                          scene_scan scan;
                                          const auto result = read_scene_tile(*files, tile, scan);
                                          const auto* error = std::get_if<scene_metadata_failure>(&result);
                                          return error && error->status == scene_metadata_status::out_of_memory;
                                      });
    scene_scan after;
    REQUIRE(std::holds_alternative<scene_surface_metadata>(read_scene_surfaces(*files, after)));
    CHECK(std::holds_alternative<tile_cell::content>(read_scene_tile(*files, tile, after)));
}

TEST_CASE("scene reach measures point-heavy shapes without a vertex allocation" *
          doctest::test_suite("map_scene_allocations")) {
    const bool measure = map_trace::environment("KE_MEASURE_SCENE_SHAPE").has_value();
    const std::uint32_t vertices = measure ? (16U * 1024U * 1024U - 10U) / 12U : 64U;
    std::vector<std::byte> payload(10U + static_cast<std::size_t>(vertices) * 12U);
    payload[0] = std::byte{0x4c};
    payload[1] = std::byte{0x43};
    payload[2] = std::byte{0x45};
    payload[3] = std::byte{0x4b};
    payload[4] = std::byte{1};
    payload[5] = std::byte{1};
    for (unsigned index = 0; index < 4; ++index)
        payload[index + 6] = static_cast<std::byte>((vertices >> (index * 8U)) & 255U);
    const auto before = allocations::scalar_allocations();
    const auto start = std::chrono::steady_clock::now();
    const auto result = read_scene_shape_reach(payload);
    const auto elapsed = std::chrono::duration<double>(std::chrono::steady_clock::now() - start).count();
    const auto after = allocations::scalar_allocations();
    REQUIRE(std::holds_alternative<double>(result));
    CHECK(after == before);
    if (measure)
        std::cout << "shape bytes=" << payload.size() << " seconds=" << elapsed << " allocations=" << after - before
                  << '\n';
}
