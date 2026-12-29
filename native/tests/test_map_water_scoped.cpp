#include "map_prefab_inventory_trace.hpp"
#include "map_session_folder.hpp"
#include "worlddata/map/normal_form.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/water_scoped.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <charconv>
#include <ostream>
#include <string>

namespace {

using namespace map_prefab_inventory_trace;
using map_session::number_of;
constexpr std::array scene_roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};

float coordinate(std::string_view text) { return std::stof(std::string(text)); }

std::string_view name(scoped_scene_status value) {
    constexpr std::array<std::string_view, 10> labels{
        "CompleteForScope", "WholeWorldComplete", "Incomplete", "Missing",    "Corrupt", "Stale",
        "CapacityExceeded", "NotRepresentable",   "Invalid",    "OutOfMemory"};
    return labels.at(static_cast<std::size_t>(value));
}

std::shared_ptr<const scene_generation> capture(const open_map& map, std::string_view fixture) {
    const auto assets = verify_assets(source(*map.lease().picture().root, fixture));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(assets));
    const auto result = scene_generation::capture(map, std::get<std::shared_ptr<const verified_assets>>(assets));
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(result));
    return std::get<std::shared_ptr<const scene_generation>>(result);
}

void compare_cell(const water_resource_cell& cell, bool visible, std::span<const std::string_view, 15> row) {
    REQUIRE(row[0] == "cell");
    CHECK(cell.key.body == row[1]);
    CHECK(cell.key.space == row[2]);
    CHECK(cell.key.fragment == (row[3] == "-" ? std::string_view{} : row[3]));
    CHECK(cell.key.address.owner_x == number_of<std::int32_t>(row[4]));
    CHECK(cell.key.address.owner_z == number_of<std::int32_t>(row[5]));
    CHECK(cell.key.address.x == number_of<std::int64_t>(row[6]));
    CHECK(cell.key.address.z == number_of<std::int64_t>(row[7]));
    const khaoz::fp::FpScope fp;
    CHECK(water_resource_identity(fp, cell.key) == row[8]);
    CHECK(hex_text(cell.digest) == row[9]);
    std::uint32_t bits{};
    const auto [end, error] = std::from_chars(row[10].data(), row[10].data() + row[10].size(), bits, 16);
    REQUIRE(error == std::errc{});
    REQUIRE(end == row[10].data() + row[10].size());
    CHECK(std::bit_cast<std::uint32_t>(cell.level) == bits);
    CHECK(cell.medium == row[11]);
    CHECK(cell.material == row[12]);
    std::size_t triangles = 0;
    for (const auto& region : cell.regions)
        triangles += region.triangles.size();
    CHECK(triangles == number_of<std::size_t>(row[13]));
    CHECK(visible == (row[14] == "1"));
}

std::string witness_digest(const water_scope_witness& witness) {
    const khaoz::fp::FpScope fp;
    auto hash = digest_stream("");
    std::string text;
    form_writer out(fp, text, member_order::written, hash);
    out.array([&] {
        out.boolean(witness.complete_for_scope);
        out.boolean(witness.whole_world_complete);
        for (const auto& rows : witness.rows)
            out.array([&] {
                rows.visit([&](std::string_view kind, std::string_view id) {
                    out.text(kind);
                    out.text(id);
                });
            });
    });
    out.flush();
    return hex_text(hash.digest());
}

void compare_window(const open_map& map, const scoped_scene& acquired,
                    const std::shared_ptr<const scene_witness>& witness, const scene_scope& scope,
                    std::span<const std::string_view, 20> row, std::span<const std::string> lines, std::size_t& at,
                    const std::array<std::string_view, 9>& receipt) {
    water_scoped_request request{scope, coordinate(row[9])};
    request.limits.pair_checks = number_of<std::int32_t>(row[10]);
    auto byte_limits = acquired.limits();
    byte_limits.demand.prepared_bytes = number_of<std::int64_t>(receipt[7]);
    auto workspace_limit = number_of<std::uint64_t>(receipt[4]);
    if (row[1] == "packed-turned-cave") {
        byte_limits.demand.prepared_bytes = std::min(byte_limits.demand.prepared_bytes, std::int64_t{5'134'868});
        workspace_limit = std::min(workspace_limit, std::uint64_t{5'043'852});
    }
    scene_acquisition_admission admission(byte_limits);
    request.admission = &admission;
    const auto result = compile_water_scoped(map, acquired, witness, request);
    CHECK(receipt[0] == row[1]);
    CHECK(receipt[1] == row[2]);
    CHECK(receipt[2] == row[3]);
    CHECK(admission.counts().retained_bytes <= number_of<std::uint64_t>(receipt[3]));
    CHECK(admission.peak_transient_bytes() <= workspace_limit);
    CHECK(admission.counts().prepared_faces == number_of<std::uint64_t>(receipt[8]));
    CHECK(witness_digest(result.witness.acquired()) == receipt[5]);
    CHECK(witness_digest(result.witness.requested()) == receipt[6]);
    CHECK(name(result.status) == row[11]);
    CHECK(bool(result.capacity) == (row[12] != "-"));
    if (result.capacity && row[12] != "-") {
        CHECK(result.capacity->budget().view() == row[12]);
        CHECK(result.capacity->actual_count() == number_of<std::int64_t>(row[13]));
        CHECK(result.capacity->limit() == number_of<std::int64_t>(row[14]));
    }
    CHECK(result.candidates == number_of<std::int64_t>(row[15]));
    CHECK(result.pair_checks == number_of<std::uint64_t>(row[16]));
    CHECK(result.witness.acquired().scope_digest == row[17]);
    REQUIRE(result.acquired.size() == number_of<std::size_t>(row[18]));
    CHECK(result.visible.size() == number_of<std::size_t>(row[19]));
    for (std::size_t n = 0; n < result.acquired.size(); ++n) {
        REQUIRE(at < lines.size());
        const auto cell = columns<15>(lines[at++], '\t');
        compare_cell(result.acquired[n], std::ranges::binary_search(result.visible, n), cell);
    }
    if (result.status == scoped_scene_status::complete_for_scope) {
        REQUIRE(result.preparation);
        CHECK(water_scoped_inventory(result) <= result.preparation->bytes() + result.witness.excluded_inventory());
    }
    if (row[1] == "packed-point-contact" || row[1] == "packed-hole") {
        request.slice_size = 1;
        scene_acquisition_admission slices(acquired.limits());
        request.admission = &slices;
        const auto rejoined = compile_water_scoped(map, acquired, witness, request);
        REQUIRE(rejoined.preparation);
        CHECK(slices.counts().transient_bytes == 0);
        CHECK(slices.counts().retained_bytes == rejoined.preparation->bytes());
        CHECK(water_scoped_inventory(rejoined) <=
              slices.counts().retained_bytes + rejoined.witness.excluded_inventory());
        CHECK(rejoined.status == result.status);
        CHECK(rejoined.pair_checks == result.pair_checks);
        CHECK(rejoined.candidates == result.candidates);
        CHECK(rejoined.witness.acquired().scope_digest == result.witness.acquired().scope_digest);
        CHECK(rejoined.visible == result.visible);
        REQUIRE(rejoined.acquired.size() == result.acquired.size());
        for (std::size_t n = 0; n < result.acquired.size(); ++n)
            CHECK(rejoined.acquired[n].digest == result.acquired[n].digest);
    }
}

scene_scope decode_scope(std::span<const std::string_view, 20> row, bool packed) {
    const auto min_x = coordinate(row[4]), min_z = coordinate(row[5]);
    const auto max_x = coordinate(row[6]), max_z = coordinate(row[7]);
    return {{{}, {min_x, min_z}, {max_x, max_z}, {}, {}, scene_roles, {}, {}},
            {min_x, packed ? -100. : -64., min_z, max_x, packed ? 100. : 32., max_z},
            packed ? scene_channels::water : scene_channels::all,
            coordinate(row[8])};
}

} // namespace

TEST_CASE("public water windows keep canonical cells and typed scope limits" *
          doctest::test_suite("map_water_scoped_seeds")) {
    const auto rows = map_session::lines_of("fixtures/map/water-scoped-cells.tsv");
    const auto receipts = map_session::lines_of("fixtures/map/water-scoped-receipts.tsv");
    std::size_t at = 0;
    std::size_t checked = 0;
    while (at < rows.size()) {
        const auto row = columns<20>(rows[at++], '\t');
        REQUIRE(row[0] == "scope");
        CAPTURE(row[1]);
        CAPTURE(row[2]);
        CAPTURE(row[3]);
        const auto root = std::filesystem::path("fixtures/map/maps") / row[1];
        const auto map = map_trace::opened(row[2] == "tiled" ? open_map::from_folder((root / "tiled").string())
                                                             : open_map::from_file((root / "whole.json").string()));
        const auto scope = decode_scope(row, false);
        auto acquired = acquire_scene(*map, capture(*map, row[1]), scope);
        REQUIRE(acquired.scene);
        REQUIRE(checked < receipts.size());
        const auto witness = std::make_shared<const scene_witness>(std::move(acquired.witness));
        compare_window(*map, *acquired.scene, witness, scope, row, rows, at, columns<9>(receipts[checked], '\t'));
        ++checked;
    }
    CHECK(checked == 30);
}

TEST_CASE("generated shaped water retains exact cells and fragment digests" *
          doctest::test_suite("map_water_scoped_seeds")) {
    const auto rows = map_session::lines_of("fixtures/map/water-scoped-generated.tsv");
    const auto receipts = map_session::lines_of("fixtures/map/water-scoped-generated-receipts.tsv");
    std::size_t at = 0;
    std::size_t checked = 0;
    while (at < rows.size()) {
        const auto full = columns<21>(rows[at++], '\t');
        const auto row = std::span<const std::string_view, 21>(full).first<20>();
        REQUIRE(row[0] == "scope");
        CAPTURE(row[1]);
        const auto map = map_trace::opened(open_map::from_memory(full[20]));
        const auto& root = *map->lease().picture().root;
        const auto assets = verify_assets(source(root, row[1], "fixtures/map/water-scoped-files.json"));
        REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(assets));
        const auto captured = scene_generation::capture(*map, std::get<std::shared_ptr<const verified_assets>>(assets));
        REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(captured));
        const auto scope = decode_scope(row, true);
        auto scene = acquire_scene(*map, std::get<std::shared_ptr<const scene_generation>>(captured), scope);
        REQUIRE(scene.scene);
        REQUIRE(checked < receipts.size());
        const auto witness = std::make_shared<const scene_witness>(std::move(scene.witness));
        compare_window(*map, *scene.scene, witness, scope, row, rows, at, columns<9>(receipts[checked], '\t'));
        ++checked;
    }
    CHECK(checked == 8);
}

TEST_CASE("water keeps its scene witness after the scene releases its receipt" *
          doctest::test_suite("map_water_scoped_ownership")) {
    const auto map = map_trace::opened(open_map::from_file("fixtures/map/maps/river/whole.json"));
    const scene_scope scope{{{}, {0.25F, 0.25F}, {0.5F, 0.5F}, {}, {}, scene_roles, {}, {}},
                            {0.25, -128, 0.25, 0.5, 128, 0.5},
                            scene_channels::water};
    const scene_acquisition_limits limits;
    scene_acquisition_admission admission(limits);
    auto captured = acquire_scene(*map, capture(*map, "river"), scope, limits, {}, &admission);
    REQUIRE(captured.scene);
    auto parent = std::make_shared<const scene_witness>(std::move(captured.witness));
    const auto scene_bytes = admission.counts().retained_bytes;
    REQUIRE(scene_bytes > 0);
    water_scoped_request request{scope};
    request.admission = &admission;
    const auto water = compile_water_scoped(*map, *captured.scene, parent, request);
    REQUIRE(water.status == scoped_scene_status::complete_for_scope);
    REQUIRE(water.preparation);
    REQUIRE_FALSE(water.acquired.empty());
    CHECK(admission.counts().retained_bytes == scene_bytes + water.preparation->bytes());
    const auto requested = witness_digest(water.witness.requested());
    const auto acquired = witness_digest(water.witness.acquired());

    const std::weak_ptr<const scoped_scene> scene = captured.scene;
    captured = {};
    parent.reset();
    CHECK(scene.expired());
    CHECK(admission.counts().retained_bytes == water.preparation->bytes());
    CHECK(witness_digest(water.witness.requested()) == requested);
    CHECK(witness_digest(water.witness.acquired()) == acquired);
}
