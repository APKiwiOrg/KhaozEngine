#include "map_leased_ground.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "map_terrain_admission.hpp"
#include "worlddata/common/sha256.hpp"
#include "worlddata/map/effective_acquire.hpp"
#include "worlddata/map/effective_context.hpp"
#include "worlddata/map/ground_topology.hpp"
#include "worlddata/map/patch_storage.hpp"
#include "worlddata/map/scene_demand.hpp"
#include "worlddata/map/surface_session.hpp"
#include "worlddata/map/terrain_boundary.hpp"
#include "worlddata/map/terrain_canonical.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cstdint>
#include <fstream>
#include <iomanip>
#include <numeric>
#include <optional>
#include <ostream>
#include <span>
#include <sstream>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace {
using namespace map_prefab_inventory_trace;

template <typename T> T integer(std::string_view text) {
    T value{};
    REQUIRE(parse_integer(text, value));
    return value;
}

template <typename T, typename... Extra> T accepted(std::variant<T, refusal, Extra...> result) {
    if (const auto* error = std::get_if<refusal>(&result))
        FAIL(static_cast<unsigned>(error->reason) << " " << error->record_id().view());
    REQUIRE(std::holds_alternative<T>(result));
    return std::get<T>(std::move(result));
}

scene_scope scope_for(std::string_view map, bool border) {
    constexpr static std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    std::array<float, 4> box{-8, -8, 16, 12};
    if (border) {
        if (map == "cave")
            box = {2, 2.5F, 6, 3.5F};
        else if (map == "stacked")
            box = {6, -3, 8, -1};
        else
            box = {-1, -1, 2, 2};
    }
    return {{{}, {box[0], box[1]}, {box[2], box[3]}, {}, {}, roles, {}, {}},
            {box[0], -64, box[1], box[2], 32, box[3]},
            scene_channels::all};
}

std::shared_ptr<const scoped_acquisition> acquire(std::string_view name, bool tiled, bool border) {
    const auto folder = std::filesystem::path("fixtures/map/maps") / std::string(name);
    auto map = accepted(tiled ? open_map::from_folder((folder / "tiled").string())
                              : open_map::from_file((folder / "whole.json").string()));
    auto lease = std::make_shared<const map_lease>(map->lease());
    const auto& picture = lease->picture();
    const auto assets = accepted(verify_assets(source(*picture.root, name)));
    const auto scene = std::get<std::shared_ptr<const scene_generation>>(scene_generation::capture(*map, assets));
    const auto scope = scope_for(name, border);
    const auto demand = discover_scene(*map, scene, scope);
    REQUIRE(demand.status == scene_status::ready);
    if (!demand.merged) {
        FAIL("scene acquisition did not produce merged terrain inputs");
        return {};
    }
    effective_enumeration_options options;
    options.root_digest = demand.merged->root_digest;
    options.authored = demand.merged->authored;
    const auto root_digest = picture.root->native_digest();
    REQUIRE(std::holds_alternative<std::string>(root_digest));
    options.native_source = effective_source_identity{std::get<std::string>(root_digest), picture.snapshot_id};
    const auto context =
        accepted(build_effective_context(accepted(enumerate_effective_children(picture.root, assets, options))));
    const auto geometry = accepted(map_leased_ground::composed(map_lease::of(lease), context->source(), context));
    return accepted(acquire_effective(geometry, {scope.surfaces, {}, 2, 2}));
}

void number(std::ostream& out, exact_value value) { out << value.numerator() << '/' << value.denominator(); }

void point(std::ostream& out, const exact_point& value) {
    number(out, value.x);
    out << ',';
    number(out, value.y);
    out << ',';
    number(out, value.z);
}

void bits(std::ostream& out, float value) {
    out << std::hex << std::setw(8) << std::setfill('0') << std::bit_cast<std::uint32_t>(value) << std::dec;
}

std::string digest(std::span<const terrain_canonical_face* const> rows) {
    khaoz::worlddata::sha256_stream hash;
    for (const auto* value : rows) {
        const auto& row = *value;
        std::ostringstream out;
        const auto& key = row.key;
        out << key.owner << '|';
        if (key.patch)
            out << key.patch->surface_id << ',' << key.patch->slot_x << ',' << key.patch->slot_z;
        else
            out << '-';
        out << '|' << key.primitive << ',' << static_cast<unsigned>(key.parent) << ',' << key.child << ','
            << static_cast<unsigned>(key.side) << ',' << static_cast<unsigned>(row.role) << '|' << row.a << ',' << row.b
            << ',' << row.c << '|';
        bits(out, row.normal.x);
        out << ',';
        bits(out, row.normal.y);
        out << ',';
        bits(out, row.normal.z);
        out << '|' << row.anchor.x << ',' << row.anchor.y << ',' << row.anchor.z << '|';
        point(out, row.triangle[0]);
        out << ';';
        point(out, row.triangle[1]);
        out << ';';
        point(out, row.triangle[2]);
        out << '|' << row.paint.underlay << ',' << row.paint.overlay << ',' << row.paint.overlay_covers << ','
            << row.paint.feather << '\n';
        const auto text = out.str();
        hash.append(std::as_bytes(std::span(text)));
    }
    std::ostringstream out;
    for (const auto byte : hash.digest())
        out << std::hex << std::setw(2) << std::setfill('0') << std::to_integer<unsigned>(byte);
    return out.str();
}
} // namespace

TEST_CASE("acquired terrain faces preserve their exact geometry, order and first preparation refusal" *
          doctest::test_suite("map_terrain_canonical_seeds")) {
    std::ifstream fixture("fixtures/map/terrain-canonical.tsv");
    REQUIRE(fixture.good());
    std::shared_ptr<const scoped_acquisition> acquired;
    std::size_t count = 0;
    for (std::string line; std::getline(fixture, line); ++count) {
        if (line.ends_with('\r'))
            line.pop_back();
        const auto row = columns<11>(line, '\t');
        CAPTURE(line);
        if (count % 3 == 0)
            acquired = acquire(row[0], row[1] == "tiled", row[2] == "border");
        REQUIRE(acquired);
        const auto bytes = row[5] == "OK"                                      ? integer<std::uint64_t>(row[9])
                           : row[5] == "Limit" && row[6] == "MaxPreparedBytes" ? 0
                                                                               : integer<std::uint64_t>(row[3]);
        auto admission = map_terrain_trace::admission({.bytes = bytes, .faces = integer<std::uint64_t>(row[4])});
        const auto result = capture_terrain(acquired->view(), admission);
        if (row[5] == "Limit") {
            REQUIRE(std::holds_alternative<refusal>(result));
            const auto& error = std::get<refusal>(result);
            CHECK(error.reason == refusal_reason::work_capacity_exceeded);
            CHECK(error.budget().view() == row[6]);
            if (row[6] == "MaxPreparedFaces") {
                CHECK(error.actual_count() == integer<std::int64_t>(row[7]));
                CHECK(error.limit() == integer<std::int64_t>(row[8]));
            } else
                CHECK(error.limit() == 0);
        } else if (row[5] == "Invalid") {
            REQUIRE(std::holds_alternative<refusal>(result));
            const auto& error = std::get<refusal>(result);
            CHECK(static_cast<unsigned>(error.reason) == integer<unsigned>(row[6]));
            CHECK(error.record_id().view() == row[7]);
            CHECK(error.surface_id().view() == row[8]);
            if (!row[9].empty())
                CHECK(error.index() == integer<std::int32_t>(row[9]));
            CHECK(error.field_path().view() == row[10]);
        } else {
            REQUIRE(row[5] == "OK");
            if (const auto* error = std::get_if<refusal>(&result))
                FAIL(static_cast<unsigned>(error->reason) << " " << error->record_id().view());
            const auto& faces = std::get<terrain_canonical>(result);
            CHECK(faces.rows.size() == integer<std::size_t>(row[6]));
            CHECK(faces.prepared_faces == integer<std::uint64_t>(row[7]));
            CHECK(faces.peak_bytes <= bytes);
            CHECK(digest(faces.rows) == row[10]);
        }
    }
    CHECK(count == 60);
}

TEST_CASE("a window knows and builds its own walls and none of a patch that it read for one record" *
          doctest::test_suite("map_terrain_canonical_seeds")) {
    constexpr static std::array roles{surface_role::support_floor, surface_role::ceiling};
    const auto map = accepted(open_map::from_file("fixtures/map/window-ground.json"));
    space_scope scope{};
    scope.minimum = {0.75F, 0.25F};
    scope.maximum = {1.25F, 0.75F};
    scope.roles = roles;
    const auto session = accepted(surface_session::open(map->lease(), scope));
    const auto window = accepted(scoped_acquisition::acquire(*session, {scope}));
    REQUIRE(window->view().status == space_acquire_status::complete);
    CHECK(window->view().record({"wall", {"ground", 20, 0}}).status == surface_patch_status::present);
    CHECK(window->view().record({"far-wall", {"ground", 20, 0}}).status == surface_patch_status::unloaded);
    const auto faces = accepted(capture_terrain(window->view(), map_terrain_trace::admission()));
    const auto built = [&](std::string_view owner) {
        return std::ranges::any_of(faces.rows, [&](const auto* row) { return row->key.owner == owner; });
    };
    CHECK(built("wall"));
    CHECK(built("across"));
    CHECK_FALSE(built("hung"));
    CHECK_FALSE(built("far-wall"));
}

TEST_CASE("sparse and disabled terrain and competing limits match managed capture" *
          doctest::test_suite("map_terrain_canonical_seeds")) {
    std::ifstream fixture("fixtures/map/terrain-canonical-directed.tsv");
    REQUIRE(fixture.good());
    std::size_t count = 0;
    for (std::string line; std::getline(fixture, line); ++count) {
        if (line.ends_with('\r'))
            line.pop_back();
        const auto row = columns<11>(line, '\t');
        CAPTURE(line);
        const auto kind = row[0];
        const bool empty = kind.starts_with("empty-");
        const bool fractional = kind == "fractional-flat-1024";
        const int width = empty || fractional || kind == "sparse" || kind == "shallow" ? 64 : 1;
        const int depth = empty || kind == "sparse" ? 64 : 1;
        const auto cells_count = static_cast<std::size_t>(width) * static_cast<std::size_t>(depth);
        const patch_key_view key{"ground", 0, 0};
        const auto at = [](int x, std::optional<std::int32_t> height) -> chain_vertex {
            return {{"ground", {x, 0, 1}}, height};
        };
        const std::array low{at(0, {}), at(kind == "bad" ? 2 : width, {})};
        const std::array upper{at(0, 100), at(width, 100)};
        const boundary_chain authored{chain_kind::authored, {}, upper};
        std::vector<std::string> names;
        names.reserve(256);
        std::vector<topology_record> records;
        if (kind == "unused" || kind == "one-strip")
            for (int i = 0; i < 256; ++i) {
                names.push_back("unused-" + std::to_string(i));
                records.push_back({names.back(), authored});
            }
        if (kind == "sparse" || kind == "shallow" || kind == "one-strip" || kind == "missing" || kind == "bad") {
            if (kind != "missing")
                records.push_back({"low", boundary_chain{chain_kind::surface_edge, key, low}});
            records.push_back({"upper", authored});
            records.push_back({"wall", wall_strip{{"low", key}, {"upper", key}, strip_facing::front, 1}});
        }
        if (kind == "two-strips" || kind == "four-strips") {
            records.push_back({"low", boundary_chain{chain_kind::surface_edge, key, low}});
            records.push_back({"upper", authored});
            constexpr std::array chain_ids{"low-0", "low-1", "low-2", "low-3"};
            constexpr std::array strip_ids{"wall-0", "wall-1", "wall-2", "wall-3"};
            const auto strips = kind == "two-strips" ? std::size_t{2} : std::size_t{4};
            for (std::size_t slot = 0; slot < strips; ++slot) {
                records.push_back({chain_ids[slot], boundary_chain{chain_kind::surface_edge, key, low}});
                records.push_back(
                    {strip_ids[slot], wall_strip{{chain_ids[slot], key}, {"upper", key}, strip_facing::front, 1}});
            }
        }
        std::vector<std::array<chain_vertex, 2>> wall_points;
        if (empty || fractional) {
            const auto strips = integer<std::size_t>(kind.substr(kind.rfind('-') + 1));
            const bool collapsed = fractional || kind == "empty-flat-1024";
            names.reserve(strips * 3);
            wall_points.reserve(strips * 2);
            const auto vertex = [&](std::size_t i, std::optional<std::int32_t> height) -> chain_vertex {
                if (fractional) {
                    constexpr std::int64_t segments = 64;
                    const auto ordinal = static_cast<std::int64_t>(i);
                    const auto across = segments * (ordinal / 62) + ordinal % 62 + 1;
                    const auto common = std::gcd(across, segments);
                    return {{key.surface_id,
                             {across / common, segments / common, static_cast<std::int32_t>(segments / common)}},
                            height};
                }
                const auto row_width = static_cast<std::size_t>(width) + 1;
                return {{key.surface_id,
                         {static_cast<std::int64_t>(i % row_width), static_cast<std::int64_t>(i / row_width), 1}},
                        height};
            };
            for (std::size_t i = 0; i < strips; ++i) {
                names.push_back("empty-" + std::to_string(i));
                const auto& id = names.back();
                names.push_back(id + "-low");
                const auto& lower = names.back();
                names.push_back(id + "-up");
                const auto& higher = names.back();
                const auto height = collapsed ? std::nullopt : std::optional<std::int32_t>{100};
                wall_points.push_back({vertex(i * 2, {}), vertex(i * 2 + 1, {})});
                records.push_back({lower, boundary_chain{chain_kind::surface_edge, key, wall_points.back()}});
                wall_points.push_back({vertex(i * 2, height), vertex(i * 2 + 1, height)});
                records.push_back(
                    {higher, boundary_chain{collapsed ? chain_kind::surface_edge : chain_kind::authored,
                                            collapsed ? std::optional{key} : std::nullopt, wall_points.back()}});
                records.push_back({id, wall_strip{{lower, key}, {higher, key}, strip_facing::front, 1}});
            }
        }
        const std::vector<std::int32_t> heights(static_cast<std::size_t>(width + 1) *
                                                static_cast<std::size_t>(depth + 1));
        const std::vector<surface_cell> cells(cells_count, {1, 0, 0, 0, 0, 1});
        std::vector<std::uint64_t> presence((cells_count + 63) / 64);
        presence.front() = empty ? 0 : 1;
        std::vector<edge_subdivision> splits;
        if (fractional) {
            constexpr std::uint32_t divided_cells = 34;
            presence.front() = (std::uint64_t{1} << divided_cells) - 1;
            for (std::int32_t x = 0; x < static_cast<std::int32_t>(divided_cells); ++x)
                splits.push_back({x, 0, static_cast<std::uint8_t>(cell_edge::north), 64});
        }
        const auto patch =
            patch_storage::retain_view({key, {0, 0, width, depth}, heights, cells, presence, {}, splits, records});
        const effective_surface surface{{"ground", imported_metre_centimetre}, {}, {}};
        const space_patch_read read{key, surface_patch_status::present, &patch, {}};
        map_effective_view view{};
        view.surfaces = {&surface, 1};
        view.reads = {&read, 1};
        view.witness.complete = true;
        const auto bytes = integer<std::uint64_t>(row[row[5] == "OK" ? 9 : 3]);
        auto admission = map_terrain_trace::admission({.bytes = bytes, .faces = integer<std::uint64_t>(row[4])});
        auto caller = admission.begin();
        caller.reserve(512);
        if (empty || fractional) {
            auto measure = map_terrain_trace::admission();
            auto measure_caller = measure.begin();
            measure_caller.reserve(512);
            const auto measured = accepted(capture_terrain(view, measure));
            CAPTURE(measured.peak_bytes);
            CHECK(measured.peak_bytes <= bytes);
        }
        const auto result = capture_terrain(view, admission, kind != "disabled");
        if (row[5] == "OK") {
            if (const auto* failure = std::get_if<refusal>(&result))
                FAIL(failure->budget().view() << ' ' << failure->actual_count() << ' ' << failure->limit());
            const auto& captured = std::get<terrain_canonical>(result);
            CHECK(captured.rows.size() == integer<std::size_t>(row[6]));
            CHECK(captured.prepared_faces == integer<std::uint64_t>(row[7]));
            CHECK(captured.peak_bytes <= bytes);
            CHECK(digest(captured.rows) == row[10]);
            if (empty || fractional || kind == "two-strips" || kind == "four-strips")
                CHECK(captured.wall_source_walks == 1);
            if (kind == "disabled") {
                CHECK_FALSE(captured.ownership);
                CHECK(captured.retained_bytes == 0);
            }
        } else {
            REQUIRE(std::holds_alternative<refusal>(result));
            const auto& failure = std::get<refusal>(result);
            CHECK(admission.counts().transient_bytes == 512);
            CHECK(admission.counts().retained_bytes == 0);
            if (row[5] == "Limit") {
                CHECK(failure.reason == refusal_reason::work_capacity_exceeded);
                CHECK(failure.budget().view() == row[6]);
                CHECK(failure.actual_count() == 2560 + static_cast<std::int64_t>(admission.counts().peak_bytes));
                CHECK(failure.actual_count() <= integer<std::int64_t>(row[7]));
                CHECK(failure.limit() == integer<std::int64_t>(row[8]));
                CHECK(admission.counts().prepared_faces == integer<std::uint64_t>(row[9]));
            } else if (row[5] == "Missing") {
                CHECK(failure.reason == refusal_reason::reference_missing);
                CHECK(failure.record_id().view() == "wall");
                CHECK_FALSE(failure.has(refusal_field::patch));
            } else {
                REQUIRE(row[5] == "Invalid");
                CHECK(static_cast<unsigned>(failure.reason) == integer<unsigned>(row[6]));
                CHECK(failure.record_id().view() == row[7]);
                CHECK(failure.patch().surface_id.view() == "ground");
                CHECK(failure.patch().slot_x == 0);
                CHECK(failure.patch().slot_z == 0);
                CHECK_FALSE(failure.has(refusal_field::surface_id));
                CHECK_FALSE(failure.has(refusal_field::related_record_id));
                CHECK_FALSE(failure.has(refusal_field::space_id));
                CHECK_FALSE(failure.has(refusal_field::resolution_status));
                CHECK_FALSE(failure.has(refusal_field::index));
                CHECK_FALSE(failure.has(refusal_field::field_path));
            }
        }
    }
    CHECK(count == 15);
}

TEST_CASE("the advancing wall boundary compares shared heights beside holes" *
          doctest::test_suite("map_terrain_canonical_seeds")) {
    const auto scene = map_terrain_trace::admission();
    auto scratch = scene.begin();
    terrain_boundary_frontier frontier(scratch, *std::pmr::get_default_resource());
    const patch_key_view key{"ground", 0, 0};
    ground_vertex shared{{1, 2, 2}, {}, {}};
    frontier.advance(0);
    frontier.observe(shared, key);
    frontier.advance(1);
    REQUIRE(exact_value::make(1, 1, shared.exact.y) == exact_status::ok);
    try {
        frontier.observe(shared, key);
        FAIL("the repeated corner disagreed with the stored height");
    } catch (const refusal_error& failure) {
        CHECK(failure.detail.reason == refusal_reason::geometry_vertex_height_mismatch);
        CHECK(failure.detail.patch().surface_id.view() == key.surface_id);
        CHECK(failure.detail.address() == shared.address);
    }
}
