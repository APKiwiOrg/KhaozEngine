#include "map_session_folder.hpp"
#include "worlddata/map/map_tile_storage.hpp"
#include "worlddata/map/scene_metadata.hpp"

#include <doctest/doctest.h>

#include <cstdint>
#include <ostream>
#include <string>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using map_session::number_of;
using map_session::split;

std::string scan_text(scene_scan_work work) {
    return std::to_string(work.tile_reads) + "," + std::to_string(work.metadata_rows) + "," +
           std::to_string(work.memberships) + "," + std::to_string(work.scanned_bytes) + "," +
           std::to_string(work.retained_bytes);
}

std::string damage(std::string payload, std::string_view kind) {
    if (kind == "t")
        payload.pop_back();
    else if (kind == "o") {
        const auto begin = payload.find("[{") + 1;
        const auto end = payload.find('}', begin);
        REQUIRE(end != std::string::npos);
        payload.replace(begin, end - begin + 1, "7");
    } else if (kind == "c") {
        const auto start = payload.find("[0.0");
        REQUIRE(start != std::string::npos);
        const auto finish = payload.find(']', start);
        payload.replace(start, finish - start + 1, "[0]");
    } else if (kind == "d") {
        for (auto at = payload.find("0.0, 0.0"); at != std::string::npos; at = payload.find("0.0, 0.0", at + 8))
            payload[at] = '1';
    }
    return payload;
}

std::string_view name_of(scene_metadata_status status) noexcept {
    switch (status) {
    case scene_metadata_status::missing:
        return "Missing";
    case scene_metadata_status::corrupt:
        return "Corrupt";
    case scene_metadata_status::incomplete:
        return "Incomplete";
    case scene_metadata_status::capacity_exceeded:
        return "CapacityExceeded";
    case scene_metadata_status::out_of_memory:
        return "OutOfMemory";
    }
    return {};
}

} // namespace

TEST_CASE("scene tile metadata charges wire bytes and preserves pinned damage refusals" *
          doctest::test_suite("map_scene")) {
    const auto lines = map_session::lines_of("fixtures/map/scene-tile-metadata.tsv");
    REQUIRE(lines.size() == 12);
    const auto input = split(lines.front(), '\t');
    REQUIRE(input.size() == 4);
    map_trace::scratch_folder folder;
    map_trace::write_bytes(folder.path / "map.json", input[2]);
    const auto folder_text = map_trace::text_of(folder.path);
    const auto location = map_tile_path(folder_text, {}, input[1]);
    const auto* path = std::get_if<map_trace::fs::path>(&location);
    REQUIRE(path);
    map_trace::fs::create_directories(path->parent_path());
    for (std::size_t index = 1; index < lines.size(); ++index) {
        const auto row = split(lines[index], '\t');
        REQUIRE(row.size() == 9);
        CAPTURE(row[1]);
        if (row[2] == "m")
            map_trace::fs::remove(*path);
        else
            map_trace::write_bytes(*path, damage(input[3], row[2]));
        const auto opened = map_trace::opened(open_map::from_folder(folder_text));
        const auto source = generation_files::open(opened->lease());
        const auto* files = std::get_if<generation_files>(&source);
        REQUIRE(files);
        scene_scan_limits limits;
        limits.scanned_bytes = number_of<std::int64_t>(row[3]);
        limits.metadata_rows = number_of<std::int32_t>(row[4]);
        scene_scan scan(limits);
        const auto actual = read_scene_tile(*files, {}, scan);
        const auto* error = std::get_if<scene_metadata_failure>(&actual);
        const bool damage_before_limit = row[1] == "damage-before-row-limit";
        CHECK((error ? name_of(error->status) : "Ready") == (damage_before_limit ? "Corrupt" : row[5]));
        if (row[2] == "d")
            CHECK(scan.work(false).scanned_bytes == static_cast<std::int64_t>(input[3].size()));
        else
            CHECK(scan_text(scan.work(error == nullptr)) == row[8]);
        if (error) {
            REQUIRE(error->detail.has_value());
            const auto detail = error->detail.value_or(refusal(refusal_reason::prefab_state_unreadable));
            if (error->status == scene_metadata_status::capacity_exceeded) {
                CHECK(std::string(detail.budget().view()) + "," + std::to_string(detail.actual_count()) + "," +
                          std::to_string(detail.limit()) ==
                      row[7]);
            } else {
                const auto raw = files->tile({});
                const auto* pinned = std::get_if<map_tile_failure>(&raw);
                REQUIRE(pinned);
                INFO("managed reason " << row[6] << ", pinned reason " << static_cast<int>(pinned->first.reason));
                CHECK(detail.reason == pinned->first.reason);
            }
        }
    }
}
