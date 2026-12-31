#include "map_prefab_inventory_trace.hpp"
#include "map_random_rows.hpp"
#include "map_random_window.hpp"
#include "map_trace_environment.hpp"
#include "worlddata/map/folder_convert.hpp"
#include "worlddata/map/folder_pages.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <filesystem>
#include <fstream>
#include <span>
#include <string>
#include <string_view>
#include <variant>

namespace {
using namespace khaoz::worlddata::map;

start_page convert_header(const map_random::old_map& old) {
    folder_budget budget;
    const auto result = convert_folder(old.map(), old.models(), budget);
    if (const auto* fault = std::get_if<convert_failure>(&result))
        FAIL("Conversion refused with " << static_cast<unsigned>(fault->fault) << " " << fault->kind.view());
    const auto& files = std::get<converted_folder>(result).files;
    const auto start = std::ranges::find(files, folder_file{folder_kind::world}, &written_file::name);
    REQUIRE(start != files.end());
    const auto bytes = std::as_bytes(std::span(start->text));
    return read_start_page({{bytes.begin(), bytes.end()}}, budget);
}

void save_extent(std::string_view file, const map_random::row& map) {
    if (const auto path = map_trace::environment("KE_RANDOM_MAP_DUMP")) {
        std::ofstream output(std::filesystem::path(*path) / file, std::ios::binary);
        output << map.json();
        REQUIRE(output.good());
    }
}

TEST_CASE("the map name index uses multiple buckets above 2048 names" * doctest::test_suite("map_random_extents")) {
    const auto source = map_prefab_inventory_trace::file("fixtures/map/maps/yard/whole.json");
    auto map = map_random::row::read(source);
    auto& spawns = map.get("spawns").elements();
    const auto sample = spawns.front();
    for (int index = 0; index < 2049; ++index) {
        auto spawn = sample;
        spawn.set("id", map_random::row::text("bucket-spawn-" + std::to_string(index)));
        spawns.push_back(std::move(spawn));
    }
    save_extent("extent-buckets.json", map);
    const map_random::old_map old(map.json());
    const auto header = convert_header(old);
    CHECK(header.id_buckets > 1);
    CHECK(header.ids.size() > 1);
}

TEST_CASE("the last world square retains its authored names and places" * doctest::test_suite("map_random_extents")) {
    const auto source = map_prefab_inventory_trace::file("fixtures/map/maps/yard/whole.json");
    const auto sample = map_random::row::read(source);
    auto map = map_random::row::read(R"({"formatVersion":9,"id":"yard","bounds":{"minX":2097088,"minZ":-64,
        "maxX":2097151,"maxZ":0},"tileSize":16,"terrain":{},"supportRecipe":"AuthoredBindingsV2",
        "resolverIdentity":{"payloadVersion":1,"resolverVersion":2},"spawns":[]})");
    map.set("terrain", sample.get("terrain"));
    auto spawn = sample.get("spawns").elements().front();
    spawn.set("x", map_random::row::integer(2097103));
    map.get("spawns").elements().push_back(std::move(spawn));
    map.set("playableBounds", map.get("bounds"));
    save_extent("extent-far.json", map);
    const map_random::old_map old(map.json());
    const auto header = convert_header(old);
    const auto* region = header.region(region_of({32767, -1}));
    REQUIRE(region != nullptr);
    CHECK(region->places.has_value());
}

} // namespace
