#include "map_session_folder.hpp"
#include "worlddata/map/asset_requests.hpp"
#include "worlddata/map/prefab_asset.hpp"
#include "worlddata/map/scene_bounds.hpp"
#include "worlddata/map/scene_dependencies.hpp"
#include "worlddata/map/scene_metadata_bytes.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <charconv>
#include <cstdint>
#include <optional>
#include <ostream>
#include <span>
#include <string>
#include <utility>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using map_session::lines_of;
using map_session::number_of;
using map_session::split;
namespace fs = map_trace::fs;

std::string bits(double value) {
    std::array<char, 16> digits{};
    const auto end =
        std::to_chars(digits.data(), digits.data() + digits.size(), std::bit_cast<std::uint64_t>(value), 16);
    const auto length = static_cast<std::size_t>(end.ptr - digits.data());
    return std::string(digits.size() - length, '0').append(digits.data(), length);
}

std::string box_text(const scene_box& box) {
    return bits(box.min_x) + "," + bits(box.min_y) + "," + bits(box.min_z) + "," + bits(box.max_x) + "," +
           bits(box.max_y) + "," + bits(box.max_z);
}

std::string error_text(const refusal& error) {
    return "E," + std::to_string(static_cast<int>(error.reason)) + "," + std::string(error.operation().view());
}

void reach(const std::vector<std::string>& row) {
    CAPTURE(row[1]);
    std::vector<std::byte> payload;
    const auto hex = std::string_view(row[2]);
    REQUIRE(hex.size() % 2 == 0);
    for (std::size_t offset = 0; offset < hex.size(); offset += 2) {
        unsigned n{};
        const auto result = std::from_chars(hex.data() + offset, hex.data() + offset + 2, n, 16);
        REQUIRE(result.ec == std::errc{});
        payload.push_back(static_cast<std::byte>(n));
    }
    const auto result = read_scene_shape_reach(payload);
    if (const auto* error = std::get_if<refusal>(&result))
        CHECK(error_text(*error) == row[3]);
    else
        CHECK(bits(*std::get_if<double>(&result)) == row[3]);
}

effective_transform pose_of(int key) noexcept {
    const auto index = static_cast<double>(key);
    return {key % 3 == 0 ? 800000.25 : -0.375 * index, 63, key % 4 == 0 ? -900000.5 : 0.625 * index, index * -0.173,
            0.25 + index * 0.125};
}

scene_box_result projected(std::string_view kind, int key) {
    const auto pose = pose_of(key);
    if (kind == "P")
        return scene_point({-4, 7, 1}, pose);
    if (kind == "L") {
        const prefab_light light{1, "light", {}, {-4, 7, 1}, {1, 1, 1}, 1, 0.125F, false, {}};
        return scene_light(light, pose);
    }
    const ground_frame frame{{{3, 7}, {1, 100}, key % 2 == 0 ? row_direction::positive_z : row_direction::negative_z},
                             0};
    return scene_rectangle({-13, -7, 31, 37}, frame, pose);
}

struct scene_root_reference {
    std::string id;
    std::string path;
    std::string hash;
};

std::shared_ptr<const asset_graph> graph_of(const std::vector<std::string>& row) {
    std::vector<scene_root_reference> text;
    for (const auto& reference : split(row[2], ';')) {
        auto fields = split(reference, ',');
        REQUIRE(fields.size() == 3);
        text.push_back({std::move(fields[0]), std::move(fields[1]), std::move(fields[2])});
    }
    std::vector<std::optional<asset_reference_input>> roots;
    roots.reserve(text.size());
    for (const auto& entry : text)
        roots.push_back(asset_reference_input{entry.id, entry.path, entry.hash, 1});
    asset_requests requests(roots);
    const auto folder = fs::path("fixtures/map/maps") / row[1];
    while (!requests.requests().empty()) {
        const auto& first = requests.requests().front();
        const auto payload = map_trace::bytes_of(folder / first.reference->path);
        requests.answer(std::as_bytes(std::span(payload)));
    }
    REQUIRE(requests.graph());
    return requests.graph();
}

void asset_box(const std::vector<std::string>& row) {
    scene_shape_reach shapes(graph_of(row));
    prefab_placement placement{};
    placement.asset_id = row[3];
    const prefab_child child{{"Placement", "subject"}, placement, {}, {}, {}};
    scene_scan scan;
    const auto result = scene_child_bounds(child, pose_of(5), shapes, scan);
    const auto* box = std::get_if<std::optional<scene_box>>(&result);
    if (!box || !*box) {
        FAIL("asset placement did not publish bounds");
        return;
    }
    CHECK(box_text(**box) == row[4]);
}

std::string dependency_text(const prefab_child& child) {
    struct captured {
        std::array<std::pair<std::string_view, std::string_view>, 128> values{};
        std::size_t size = 0;
        bool overflow = false;
    } keys;
    const auto failure = scene_dependencies(child, {&keys, [](void* context, scene_dependency_key key) noexcept {
                                                        auto& result = *static_cast<captured*>(context);
                                                        if (result.size == result.values.size()) {
                                                            result.overflow = true;
                                                            return;
                                                        }
                                                        result.values[result.size++] = {key.kind, key.id};
                                                    }});
    REQUIRE_FALSE(failure);
    REQUIRE_FALSE(keys.overflow);
    std::string result;
    for (const auto& [kind, id] : std::span(keys.values).first(keys.size)) {
        if (!result.empty())
            result += ';';
        result.append(kind).append(",").append(id);
    }
    return result.empty() ? "-" : result;
}

std::string count_text(const scene_bytes_result& result) {
    REQUIRE(std::holds_alternative<std::int64_t>(result));
    return std::to_string(*std::get_if<std::int64_t>(&result));
}

void prefab_metadata(const std::vector<std::string>& row) {
    REQUIRE(row.size() == 9);
    const auto graph = graph_of(row);
    const auto* resource = graph->find_resource(row[3]);
    REQUIRE(resource);
    const auto payload = resource->payload();
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast): Char views can alias byte storage.
    const std::string_view source(reinterpret_cast<const char*>(payload.data()), payload.size());
    auto prefab = read_prefab_asset({source, row[3]});
    const auto* asset = std::get_if<std::unique_ptr<const payload_file<prefab_asset>>>(&prefab);
    REQUIRE(asset);
    const auto& children = (*asset)->data().children;
    const auto child = std::ranges::find_if(
        children, [&](const prefab_child& value) { return value.key.kind == row[4] && value.key.key == row[5]; });
    REQUIRE(child != children.end());
    CHECK(dependency_text(*child) == row[6]);
    CHECK(count_text(scene_child_bytes(*child)) == row[7]);
    scene_scan scan;
    scene_shape_reach shapes(graph);
    const auto result = scene_child_bounds(*child, pose_of(5), shapes, scan);
    const auto* bounds = std::get_if<std::optional<scene_box>>(&result);
    REQUIRE(bounds);
    CHECK((*bounds ? box_text(**bounds) : "-") == row[8]);
}

void water_metadata(const std::vector<std::string>& row) {
    REQUIRE(row.size() == 5);
    constexpr lattice_frame frame{{3, 7}, {1, 100}, row_direction::negative_z};
    constexpr std::array rects{water_rect{-3, -2, 19, 2}};
    constexpr std::array ring{lattice_address{-17, -21, 2}, lattice_address{61, 29, 1}, lattice_address{19, 0, 1}};
    const std::array<water_ring, 1> rings{std::span(ring)};
    constexpr std::array covers{record_ref{"space", {"floor", 0, 0}}, record_ref{"space", {"floor", 0, 0}}};
    const std::array bodies{water_body{"pool", 0, "water", "material", {frame, rects, rings}, covers, "\xe6\xb0\xb4"}};
    const prefab_child child{
        {"WaterBody", "pool"}, prefab_water_child{water_block::retain_views({}, bodies)}, {}, {}, {}};
    CHECK(count_text(scene_water_bytes(bodies.front())) == row[1]);
    CHECK(count_text(scene_child_bytes(child)) == row[2]);
    CHECK(dependency_text(child) == row[3]);
    const auto result = scene_domain(bodies.front().domain, pose_of(7));
    REQUIRE(std::holds_alternative<scene_box>(result));
    CHECK(box_text(*std::get_if<scene_box>(&result)) == row[4]);
}

void instance_metadata(const std::vector<std::string>& row) {
    prefab_instance instance{};
    instance.id = "h\xc3\xa9";
    instance.resource_id = "building";
    const std::string hash(64, 'a');
    instance.resource_sha256 = hash;
    const prefab_child_key placement{"Placement", "caf\xc3\xa9"};
    const prefab_child_key other{"Placement", "other"};
    instance.bindings.entries.push_back({placement, "world", {}, true});
    prefab_placement value{};
    value.asset_id = "model";
    value.kind = "mesh";
    value.tags.push_back("\xe6\xa0\x91");
    auto added = std::make_unique<prefab_child>(prefab_child{other, std::move(value), {}, {}, {}});
    auto previous = std::make_unique<prefab_override>();
    previous->child = placement;
    auto& edit = previous->value.emplace<prefab_placement_override>();
    edit.asset_id = "new";
    edit.tags.emplace(std::vector<std::string_view>{"\xc3\xa9", "tag"});
    instance.overrides.resize(2);
    instance.overrides[0].child = placement;
    instance.overrides[0].value.emplace<prefab_remove_override>().previous = std::move(previous);
    instance.overrides[1].child = other;
    instance.overrides[1].value.emplace<prefab_add_override>().value = std::move(added);
    CHECK(count_text(scene_instance_bytes(instance)) == row[1]);
}

void foliage_metadata(const std::vector<std::string>& row) {
    REQUIRE(row.size() == 7);
    const auto graph = graph_of(row);
    const auto folder = fs::path("fixtures/map/maps") / row[1];
    const auto opened = map_trace::opened(open_map::from_file(map_trace::text_of(folder / "whole.json")));
    const auto lease = opened->lease();
    const auto* layers = lease.picture().root->foliage();
    REQUIRE(layers);
    const auto layer = std::ranges::find(layers->layers, row[3], &foliage::layer::id);
    REQUIRE(layer != layers->layers.end());
    CHECK(count_text(scene_foliage_bytes(*layer)) == row[4]);
    const auto radius = scene_foliage_radius(*layer, *graph);
    REQUIRE(std::holds_alternative<double>(radius));
    CHECK(bits(*std::get_if<double>(&radius)) == row[5]);
    const auto box = scene_foliage_bounds(*layer, {-1, 2}, *std::get_if<double>(&radius));
    REQUIRE(std::holds_alternative<scene_box>(box));
    CHECK(box_text(*std::get_if<scene_box>(&box)) == row[6]);
}

std::string work_text(scene_scan_work work) {
    return std::to_string(work.tile_reads) + "," + std::to_string(work.metadata_rows) + "," +
           std::to_string(work.memberships) + "," + std::to_string(work.scanned_bytes) + "," +
           std::to_string(work.retained_bytes);
}

std::string capacity_text(const refusal& detail) {
    return std::string(detail.budget().view()) + "," + std::to_string(detail.actual_count()) + "," +
           std::to_string(detail.limit());
}

void account(const std::vector<std::string>& row) {
    const auto values = split(row[1], ',');
    REQUIRE(values.size() == 5);
    scene_scan scan({65536, number_of<std::int32_t>(values[0]), number_of<std::int32_t>(values[2]),
                     number_of<std::int32_t>(values[1]), number_of<std::int64_t>(values[3]),
                     number_of<std::int64_t>(values[4])});
    std::optional<refusal> error;
    for (const auto& op : split(row[2], ';')) {
        const auto command = split(op, ',');
        REQUIRE(command.size() == 3);
        const auto amount = number_of<std::uint64_t>(command[1]);
        if (command[0] == "r")
            error = scan.retain(amount, number_of<std::uint64_t>(command[2]));
        else if (command[0] == "s")
            error = scan.scan(amount);
        else if (command[0] == "b")
            error = scan.retain_bytes(amount);
        else if (command[0] == "w")
            error = scan.reserve_working_bytes(amount);
        else if (command[0] == "f")
            scan.release_working_bytes(amount);
        else
            error = scan.scratch(amount);
        if (error)
            break;
    }
    CHECK((error ? capacity_text(*error) : "-") == row[3]);
    CHECK(work_text(scan.work(!error)) == row[4]);
}

generation_files files_of(const std::string& name, bool tiled) {
    const auto folder = fs::path("fixtures/map/maps") / name;
    const auto opened = map_trace::opened(tiled ? open_map::from_folder(map_trace::text_of(folder / "tiled"))
                                                : open_map::from_file(map_trace::text_of(folder / "whole.json")));
    auto files = generation_files::open(opened->lease());
    REQUIRE(std::holds_alternative<generation_files>(files));
    return std::move(*std::get_if<generation_files>(&files));
}

void surfaces(const std::vector<std::string>& row) {
    scene_scan scan;
    const auto files = files_of(row[1], row[2] == "tiled");
    auto result = read_scene_surfaces(files, scan);
    const auto* metadata = std::get_if<scene_surface_metadata>(&result);
    REQUIRE(metadata);
    CHECK(work_text(scan.work(true)) == row[3]);
    std::string actual;
    for (const auto* entry : metadata->entries()) {
        if (!actual.empty())
            actual += ';';
        const auto& key = entry->key;
        actual += key.surface_id + "," + std::to_string(key.slot_x) + "," + std::to_string(key.slot_z) + "," +
                  entry->semantic_sha256;
    }
    CHECK(actual == row[4]);
}

std::string placement_ids(const map_tile_lists& lists) {
    std::string ids;
    if (!lists.placements) {
        FAIL("scene tile omitted placements");
        return ids;
    }
    for (const auto& placement : *lists.placements) {
        if (!placement) {
            FAIL("scene tile admitted a null placement");
            return ids;
        }
        if (!ids.empty())
            ids += ';';
        ids.append(lists.view(placement->id).value_or(""));
    }
    return ids;
}

void tile(const std::vector<std::string>& row) {
    scene_scan scan;
    const auto files = files_of(row[1], true);
    const auto result =
        read_scene_tile(files, {number_of<std::int32_t>(row[2]), number_of<std::int32_t>(row[3])}, scan);
    const auto* loaded = std::get_if<tile_cell::content>(&result);
    REQUIRE(loaded);
    REQUIRE(*loaded);
    CHECK(work_text(scan.work(true)) == row[4]);
    CHECK(placement_ids((*loaded)->lists) == row[5]);
}

void resident_tile(const std::vector<std::string>& row) {
    const auto files = files_of(row[1], false);
    auto lists = read_map_document_lists(*files.lease().picture().root);
    REQUIRE(std::holds_alternative<map_tile_lists>(lists));
    auto payload =
        std::make_shared<const map_tile_content>(map_tile_content{{}, std::move(*std::get_if<map_tile_lists>(&lists))});
    scene_scan scan;
    const auto read = read_scene_resident_tile(std::move(payload), row[2] == "1", scan);
    CHECK(work_text(scan.work(row[3] == "Ready")) == row[4]);
    if (const auto* rejected = std::get_if<scene_metadata_failure>(&read)) {
        CHECK(row[3] == "Incomplete");
        CHECK(rejected->status == scene_metadata_status::incomplete);
        return;
    }
    CHECK(row[3] == "Ready");
    const auto& saved = **std::get_if<tile_cell::content>(&read);
    CHECK(placement_ids(saved.lists) == row[5]);
}

} // namespace

TEST_CASE("scene bounds and shape reach preserve managed numbers and refusals" * doctest::test_suite("map_scene")) {
    const auto lines = lines_of("fixtures/map/scene-discovery.tsv");
    REQUIRE(lines.size() >= 60);
    for (const auto& line : lines) {
        const auto row = split(line, '\t');
        REQUIRE(row.size() >= 2);
        CAPTURE(row[0]);
        CAPTURE(row[1]);
        if (row[0] == "K")
            reach(row);
        else if (row[0] == "A")
            asset_box(row);
        else if (row[0] == "D")
            prefab_metadata(row);
        else if (row[0] == "W")
            water_metadata(row);
        else if (row[0] == "I")
            instance_metadata(row);
        else if (row[0] == "F")
            foliage_metadata(row);
        else {
            const auto result = projected(row[0], number_of<int>(row[1]));
            REQUIRE(std::holds_alternative<scene_box>(result));
            CHECK(box_text(*std::get_if<scene_box>(&result)) == row[2]);
        }
    }
}

TEST_CASE("scene metadata budgets and rows match the managed scan" * doctest::test_suite("map_scene")) {
    const auto lines = lines_of("fixtures/map/scene-metadata.tsv");
    REQUIRE(lines.size() >= 24);
    for (const auto& line : lines) {
        const auto row = split(line, '\t');
        REQUIRE(row.size() >= 5);
        CAPTURE(row[0]);
        CAPTURE(row[1]);
        CAPTURE(row[2]);
        if (row[0] == "C")
            account(row);
        else if (row[0] == "S")
            surfaces(row);
        else if (row[0] == "M") {
            const auto files = files_of(row[1], true);
            scene_scan_limits limits;
            limits.tiles = number_of<std::int32_t>(row[2]);
            const auto result = scene_scan(limits).admit_tiles(files.lease().picture().root->tiles().size());
            CHECK((result ? "CapacityExceeded" : "Ready") == row[3]);
            CHECK((result ? capacity_text(*result) : "-") == row[4]);
        } else if (row[0] == "N")
            resident_tile(row);
        else
            tile(row);
    }
}

TEST_CASE("seeded shapes keep directed bounds and refusal order" * doctest::test_suite("map_scene_seeds")) {
    const auto lines = lines_of("fixtures/map/scene-shape-seeds.tsv");
    REQUIRE(lines.size() == 80);
    for (const auto& line : lines)
        reach(split(line, '\t'));
}
