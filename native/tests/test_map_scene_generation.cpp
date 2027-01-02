#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/scene_generation.hpp"

#include <doctest/doctest.h>

#include <bit>
#include <charconv>
#include <fstream>
#include <ostream>
#include <string>
#include <string_view>
#include <vector>

namespace {
using namespace map_prefab_inventory_trace;

std::string key_text(scene_dependency_key key) { return std::string(key.kind) + ":" + std::string(key.id); }

template <typename Rows, typename Render> std::string joined(const Rows& rows, Render render) {
    std::string text;
    for (const auto& row : rows) {
        if (!text.empty())
            text.push_back(',');
        text += render(row);
    }
    return text;
}

std::string_view status_text(scene_status status) noexcept {
    switch (status) {
    case scene_status::ready:
        return "Ready";
    case scene_status::invalid:
        return "Invalid";
    case scene_status::incomplete:
        return "Incomplete";
    case scene_status::missing:
        return "Missing";
    case scene_status::corrupt:
        return "Corrupt";
    case scene_status::stale:
        return "Stale";
    case scene_status::not_representable:
        return "NotRepresentable";
    case scene_status::capacity_exceeded:
        return "CapacityExceeded";
    case scene_status::out_of_memory:
        return "OutOfMemory";
    }
    return {};
}

std::int64_t integer(std::string_view text) {
    std::int64_t value{};
    const auto result = std::from_chars(text.data(), text.data() + text.size(), value);
    REQUIRE(result.ec == std::errc{});
    REQUIRE(result.ptr == text.data() + text.size());
    return value;
}

scene_scan_limits limits_from(std::string_view name, std::int64_t limit) {
    scene_scan_limits limits;
    if (name == "tiles")
        limits.tiles = static_cast<std::int32_t>(limit);
    else if (name == "rows")
        limits.metadata_rows = static_cast<std::int32_t>(limit);
    else if (name == "memberships")
        limits.memberships = static_cast<std::int32_t>(limit);
    else if (name == "bytes")
        limits.metadata_bytes = limit;
    else if (name == "scanned")
        limits.scanned_bytes = limit;
    return limits;
}

std::shared_ptr<const scene_generation> capture(std::span<const std::string_view, 16> row) {
    const auto scene = row[1];
    const auto form = row[2];
    const bool united = scene == "roof-thrice", grouped = scene == "roof-groups";
    const auto place = grouped ? std::string_view("rooms") : scene;
    const auto folder = std::filesystem::path("fixtures/map/maps") / place;
    const auto opened = united            ? open_map::from_file("fixtures/map/placement-cell-roof-thrice.json")
                        : grouped         ? open_map::from_file("fixtures/map/scene-roof-groups.json")
                        : form == "whole" ? open_map::from_file((folder / "whole.json").string())
                                          : open_map::from_folder((folder / "tiled").string());
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    const auto& map = *std::get<std::unique_ptr<open_map>>(opened);
    const auto lease = map.lease();
    const auto verified =
        verify_assets(united ? placement_union_graph(*lease.picture().root) : source(*lease.picture().root, place));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(verified));
    const auto limits = limits_from(row[3], integer(row[4]));
    const auto& assets = std::get<std::shared_ptr<const verified_assets>>(verified);
    const auto result = scene_generation::capture(map, assets, limits);
    const auto* error = std::get_if<scene_capture_failure>(&result);
    const auto status = error ? error->status : scene_status::ready;
    CAPTURE(row[3]);
    CAPTURE(row[4]);
    CAPTURE(error && error->detail ? static_cast<unsigned>(error->detail->reason) : 0U);
    REQUIRE(status_text(status) == row[5]);
    const auto generation = error ? nullptr : std::get<std::shared_ptr<const scene_generation>>(result);
    if (generation)
        CHECK(generation->digest() == row[6]);
    const auto work = error ? error->work : generation->work();
    CHECK(work.tile_reads == integer(row[7]));
    CHECK(work.metadata_rows == integer(row[8]));
    CHECK(work.memberships == integer(row[9]));
    CHECK(work.scanned_bytes == integer(row[10]));
    CHECK(work.retained_bytes == integer(row[11]));
    CHECK(work.roof_name_bytes == integer(row[15]));
    if (row[12] != "-") {
        REQUIRE(error != nullptr);
        REQUIRE(error->detail.has_value());
        const auto& detail = filled(error->detail);
        CHECK(detail.budget().view() == row[12]);
        CHECK(detail.actual_count() == integer(row[13]));
        CHECK(detail.limit() == integer(row[14]));
    }
    if (scene == "rooms" && form == "whole" && row[3] == "bytes") {
        REQUIRE(generation != nullptr);
        auto tight_limits = limits;
        --tight_limits.metadata_bytes;
        const auto tight = scene_generation::capture(map, assets, tight_limits);
        const auto* denied = std::get_if<scene_capture_failure>(&tight);
        REQUIRE(denied != nullptr);
        REQUIRE(denied->status == scene_status::capacity_exceeded);
        REQUIRE(denied->detail.has_value());
        const auto& detail = filled(denied->detail);
        CHECK(detail.budget().view() == "MaxMetadataBytes");
        CHECK(detail.actual_count() == limits.metadata_bytes);
        CHECK(detail.limit() == tight_limits.metadata_bytes);
        CHECK(denied->work.retained_bytes == 0);
    }
    return generation;
}

void check_resource(const scene_resource& resource, const std::array<std::string_view, 11>& row) {
    CAPTURE(row[1]);
    CHECK(key_text(resource.key) == row[1]);
    CHECK(resource.storage.x == integer(row[2]));
    CHECK(resource.storage.z == integer(row[3]));
    CHECK(resource.digest == row[4]);
    REQUIRE(resource.bounds.has_value() == (row[5] != "-"));
    if (!resource.bounds)
        return;
    const auto& b = *resource.bounds;
    const std::array values{b.min_x, b.min_y, b.min_z, b.max_x, b.max_y, b.max_z};
    for (std::size_t index = 0; index < values.size(); ++index) {
        CAPTURE(index);
        CHECK(std::bit_cast<std::int64_t>(values[index]) == integer(row[index + 5]));
    }
}

} // namespace

TEST_CASE("generation capture publishes the managed rows, bounds and work" *
          doctest::test_suite("map_scene_generation")) {
    std::ifstream trace("fixtures/map/scene-generation.tsv");
    REQUIRE(trace.good());
    std::string line;
    std::shared_ptr<const scene_generation> generation;
    std::size_t resources = 0, owners = 0, scenes = 0;
    bool compare = false;
    const auto finish = [&] {
        if (generation && compare) {
            CHECK(resources == generation->metadata().size());
            CHECK(owners == generation->contents().owners.size());
        }
    };
    while (std::getline(trace, line)) {
        if (!line.empty() && line.back() == '\r')
            line.pop_back();
        if (line.starts_with("S\t")) {
            finish();
            const auto row = columns<16>(line, '\t');
            CAPTURE(row[1]);
            CAPTURE(row[2]);
            generation = capture(row);
            resources = 0;
            owners = 0;
            compare = row[3] == "default";
            ++scenes;
        } else if (line.starts_with("A\t")) {
            const auto row = columns<2>(line, '\t');
            REQUIRE(generation != nullptr);
            const auto actual = joined(generation->contents().required_assets, [](const auto& id) { return id; });
            CHECK(actual == row[1]);
        } else if (line.starts_with("R\t")) {
            REQUIRE(generation != nullptr);
            REQUIRE(resources < generation->metadata().size());
            check_resource(*generation->metadata()[resources++], columns<11>(line, '\t'));
        } else {
            const auto row = columns<4>(line, '\t');
            REQUIRE(generation != nullptr);
            const auto& by_id = generation->contents().owners;
            const auto found = by_id.find(row[1]);
            CAPTURE(row[1]);
            REQUIRE(found != by_id.end());
            CHECK(joined(found->second.resources, key_text) == row[2]);
            CHECK(joined(found->second.owner_edges, [](auto id) { return id; }) == row[3]);
            ++owners;
        }
    }
    finish();
    CHECK(scenes > 0);
}
