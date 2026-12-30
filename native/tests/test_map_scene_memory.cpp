#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "map_trace_environment.hpp"
#include "worlddata/map/asset_requests.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/scene_metadata.hpp"
#include "worlddata/map/scene_shape_reach.hpp"

#include <doctest/doctest.h>

#include <array>
#include <chrono>
#include <cstddef>
#include <cstdint>
#include <iostream>
#include <memory>
#include <optional>
#include <span>
#include <string>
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

std::span<const std::byte> shape_bytes(std::string_view text) noexcept { return std::as_bytes(std::span(text)); }

std::shared_ptr<const asset_graph> captured_shape() {
    constexpr std::string_view payload = "opaque collision";
    const auto digest = hex_text(khaoz::worlddata::sha256(shape_bytes(payload)));
    const auto manifest =
        std::string(
            R"({"payloadVersion":1,"assets":[],"resources":[{"reference":{"id":"shape","path":"shape","sha256":")") +
        digest + R"(","payloadVersion":1},"kind":"Collider","dependencies":[]}]})";
    const auto manifest_digest = hex_text(khaoz::worlddata::sha256(shape_bytes(manifest)));
    const std::array<std::optional<asset_reference_input>, 1> roots{
        asset_reference_input{"root", "root", manifest_digest, 1}};
    asset_requests requests(roots);
    REQUIRE(requests.requests().size() == 1);
    requests.answer(shape_bytes(manifest));
    REQUIRE(requests.requests().size() == 1);
    requests.answer(shape_bytes(payload));
    auto graph = requests.graph();
    REQUIRE(graph);
    return graph;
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

TEST_CASE("scene shape cache admits a verified resource once and releases failed allocations" *
          doctest::test_suite("map_scene_allocations")) {
    const auto graph = captured_shape();
    asset_descriptor asset;
    asset.collision_resource_id = "shape";
    scene_shape_reach cached(graph);
    scene_scan scan;
    CHECK(std::holds_alternative<double>(cached.radius(asset, scan)));
    const auto counts = scan.work(true);
    CHECK(counts.scanned_bytes > 0);
    CHECK(counts.retained_bytes > 0);
    CHECK(std::holds_alternative<double>(cached.radius(asset, scan)));
    CHECK(scan.work(true).scanned_bytes == counts.scanned_bytes);
    CHECK(scan.work(true).retained_bytes == counts.retained_bytes);

    std::ptrdiff_t live = 0;
    bool leaked = false;
    allocations::fail_each_allocation([&] { live = allocations::live_allocations(); },
                                      [&] {
                                          const auto read = [&] {
                                              scene_shape_reach draft(graph);
                                              scene_scan account;
                                              return draft.radius(asset, account);
                                          }();
                                          const auto* error = std::get_if<refusal>(&read);
                                          leaked = leaked || allocations::live_allocations() != live;
                                          return error && error->reason == refusal_reason::out_of_memory;
                                      });
    CHECK_FALSE(leaked);
}
