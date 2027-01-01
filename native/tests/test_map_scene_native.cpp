#include "map_leased_ground.hpp"
#include "map_session_folder.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/scene_native.hpp"

#include <doctest/doctest.h>

#include <cstddef>
#include <cstdint>
#include <optional>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using map_session::number_of;
using map_session::split;
namespace fs = map_trace::fs;

std::string key_text(patch_key_view key) {
    return std::string(key.surface_id) + "," + std::to_string(key.slot_x) + "," + std::to_string(key.slot_z);
}

std::string capacity_text(const std::optional<refusal>& capacity) {
    if (!capacity)
        return "-";
    return std::string(capacity->budget().view()) + "," + std::to_string(capacity->actual_count()) + "," +
           std::to_string(capacity->limit());
}

std::string_view status_text(scene_native_status status) noexcept {
    switch (status) {
    case scene_native_status::incomplete:
        return "Incomplete";
    case scene_native_status::missing:
        return "Missing";
    case scene_native_status::corrupt:
        return "Corrupt";
    case scene_native_status::capacity_exceeded:
        return "CapacityExceeded";
    case scene_native_status::not_representable:
        return "NotRepresentable";
    }
    return "";
}

std::vector<patch_key_view> keys_from(const std::vector<std::string>& encoded,
                                      std::vector<std::vector<std::string>>& fields) {
    std::vector<patch_key_view> keys;
    fields.reserve(encoded.size());
    for (const auto& key : encoded) {
        if (key.empty())
            continue;
        const auto& parts = fields.emplace_back(split(key, ','));
        REQUIRE(parts.size() == 3);
        keys.push_back({parts[0], number_of<std::int64_t>(parts[1]), number_of<std::int64_t>(parts[2])});
    }
    return keys;
}

scene_native_limits limits_from(std::string_view input) {
    const auto fields = split(input, ',');
    REQUIRE(fields.size() == 13);
    const auto limit = [&](std::size_t index) { return number_of<std::int32_t>(fields[index]); };
    return {{limit(1), limit(2), limit(3), limit(4), limit(5), limit(6),
             space_refinement_limits{limit(7), limit(8), limit(9), limit(10), limit(11), limit(12)}},
            limit(0)};
}

void compare(const std::vector<std::string>& row, map_lease lease) {
    std::vector<std::vector<std::string>> key_fields;
    const auto keys = keys_from(split(row[4], ' '), key_fields);
    scene_native_work work;
    const auto answer = map_leased_ground::native(std::move(lease), keys, limits_from(row[6]), work);
    REQUIRE_FALSE(std::holds_alternative<refusal>(answer));
    CHECK(work.patch_scopes == number_of<std::int32_t>(row[9]));
    if (const auto* failure = std::get_if<scene_native_failure>(&answer)) {
        CHECK(status_text(failure->status) == row[7]);
        CHECK(capacity_text(failure->capacity) == row[8]);
        return;
    }
    CHECK(row[7] == "Complete");
    const auto& result = std::get<scene_native_input>(answer);
    const auto surfaces = row[10] == "-" ? std::vector<std::string>{} : split(row[10], ' ');
    const auto patches = row[11] == "-" ? std::vector<std::string>{} : split(row[11], ' ');
    REQUIRE(result.surfaces.size() == surfaces.size());
    REQUIRE(result.patches.size() == patches.size());
    for (std::size_t i = 0; i < surfaces.size(); ++i) {
        const auto& surface = *result.surfaces[i];
        CHECK(std::string(surface.ground.id) + "=" + surface.row->semantic_sha256.value_or("") == surfaces[i]);
    }
    for (std::size_t i = 0; i < patches.size(); ++i) {
        const auto& patch = result.patches[i];
        REQUIRE(patch.payload);
        CHECK(key_text(patch.payload->data().key) + "=" + patch.digest == patches[i]);
    }
}

} // namespace

TEST_CASE("scene native dependencies match the managed ordered acquisitions" *
          doctest::test_suite("map_scene_native")) {
    const auto rows = map_session::lines_of("fixtures/map/scene-native.tsv");
    REQUIRE_FALSE(rows.empty());
    const map_trace::scratch_folder scratch;
    const auto work = map_trace::long_path(scratch.path);
    const auto dense_folder = work / "dense";
    map_session::restore(dense_folder, map_session::files_of_map("dense"));
    const auto dense = map_trace::opened(open_map::from_folder(map_trace::text_of(dense_folder)));
    const auto ladder =
        map_trace::opened(open_map::from_memory(map_trace::bytes_of("fixtures/map/scene-native-ladder.tsv")));
    for (const auto& line : rows) {
        const auto row = split(line, '\t');
        REQUIRE(row.size() == 12);
        CAPTURE(row[0]);
        CAPTURE(row[1]);
        CAPTURE(row[2]);
        CAPTURE(row[6]);
        if (row[0] == "ladder") {
            compare(row, ladder->lease());
            continue;
        }
        if (row[0] == "dense") {
            compare(row, dense->lease());
            continue;
        }
        const auto folder = fs::path("fixtures/map/maps") / row[0];
        const auto damaged_folder = work / "damaged";
        const bool mutate = row[3] != "-";
        if (mutate)
            map_session::restore(damaged_folder, map_session::files_of_map(row[0]));
        const auto map = map_trace::opened(
            row[1] == "whole" ? open_map::from_file(map_trace::text_of(folder / "whole.json"))
                              : open_map::from_folder(map_trace::text_of(mutate ? damaged_folder : folder / "tiled")));
        auto pinned = map->lease();
        if (mutate)
            map_session::damage(damaged_folder, row[3]);
        compare(row, std::move(pinned));
    }
}

TEST_CASE("a scene dependency leases a patch past the session and map" * doctest::test_suite("map_scene_native")) {
    const auto folder = fs::path("fixtures/map/maps/river/tiled");
    auto map = map_trace::opened(open_map::from_folder(map_trace::text_of(folder)));
    const patch_key_view key{"floor", 0, 0};
    scene_native_work work;
    auto result = map_leased_ground::native(map->lease(), std::span(&key, 1), {}, work);
    const auto* acquired = std::get_if<scene_native_input>(&result);
    REQUIRE(acquired);
    REQUIRE_FALSE(acquired->patches.empty());
    const auto& patch = acquired->patches.front();
    map.reset();
    REQUIRE(patch.payload);
    const auto digest = surface_patch_digest(*patch.payload);
    REQUIRE(std::holds_alternative<khaoz::worlddata::digest256>(digest));
    CHECK(hex_text(std::get<khaoz::worlddata::digest256>(digest)) == patch.digest);
}
