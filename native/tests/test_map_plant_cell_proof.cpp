#include "common/fp_scope.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/patch_storage.hpp"
#include "worlddata/map/plant_cell_proof.hpp"
#include "worlddata/map/plant_ground.hpp"
#include "worlddata/map/plant_world_paint.hpp"
#include "worlddata/map/refusal_error.hpp"
#include "worlddata/map/scoped_scene.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <fstream>
#include <limits>
#include <memory>
#include <ostream>
#include <string>
#include <string_view>
#include <tuple>
#include <vector>

namespace {

namespace map = khaoz::worlddata::map;
namespace foliage = map::foliage;

constexpr std::array<std::string_view, 28> proof_scenes{
    "constant",
    "touching-room",
    "touching-ring",
    "window-edge",
    "second-footprint",
    "other-floor",
    "reference-height",
    "search-band",
    "near-zero",
    "fallback",
    "space-without-footprint",
    "opening",
    "portal",
    "link",
    "seam",
    "indoor-span",
    "half-metre",
    "other-unit",
    "other-rows",
    "posed",
    "unavailable",
    "constant-space",
    "acquired-edge",
    "unprepared-other-floor",
    "minimum-coordinate",
    "other-lattice",
    "other-lattice-clear",
    "posed-room-clear",
};
constexpr map::patch_key_view floor_key{"floor", 0, 0};
constexpr map::record_ref outside_ref{"outside", floor_key};
constexpr map::record_ref room_ref{"room", floor_key};
constexpr map::ground_frame cell_frame{{{1, 1}, {1, 100}, map::row_direction::positive_z}, 0};
constexpr std::array<std::int32_t, 1> proof_slots{5 * 64 + 5};
constexpr std::array<std::int32_t, 1> opening_slots{7 * 64 + 7};
constexpr std::array<map::water_rect, 1> room_rectangles{{{6, 5, 7, 6}}};
constexpr std::array<map::lattice_address, 4> ring_vertices{{{6, 5, 1}, {7, 5, 1}, {7, 6, 1}, {6, 6, 1}}};
constexpr std::array<map::water_ring, 1> room_rings{ring_vertices};
constexpr std::array<map::lattice_vertex, 2> portal_vertices{{{"floor", {7, 7, 1}}, {"floor", {8, 7, 1}}}};
constexpr std::array<map::chain_vertex, 2> band_vertices{{{portal_vertices[0], {}}, {portal_vertices[1], {}}}};
constexpr map::surface_edge_ref proof_edge{floor_key, portal_vertices[0], portal_vertices[1]};

void add_records(map::patch_storage& target, std::string_view scene) {
    target.records.push_back({"outside", map::space_record{map::space_kind::exterior, {}, {}, {}, {}, {}, {}}});
    if (scene == "constant-space")
        target.records.push_back({"aardvark", map::space_record{map::space_kind::exterior, {}, {}, {}, {}, {}, {}}});
    if (scene == "reference-height" || scene == "search-band" || scene == "second-footprint" ||
        scene == "constant-space") {
        const map::space_footprint footprint{outside_ref,
                                             floor_key,
                                             proof_slots,
                                             {map::bound_kind::support_floor, "floor", {}},
                                             {map::bound_kind::open_top, {}, {}}};
        target.records.push_back({"a", footprint});
        if (scene == "second-footprint")
            target.records.push_back({"b", footprint});
    }
    if (scene == "touching-room" || scene == "touching-ring" || scene == "indoor-span" || scene == "posed-room-clear")
        target.records.push_back({"room", map::space_record{map::space_kind::room, outside_ref, {}, {}, {}, {}, {}}});
    if (scene == "touching-room" || scene == "posed-room-clear")
        target.records.push_back(
            {"prism",
             map::prism_domain{
                 room_ref, outside_ref, "instance", "storey", {cell_frame.lattice, room_rectangles, {}}, 0.0F, 2.0F}});
    if (scene == "touching-ring")
        target.records.push_back(
            {"prism",
             map::prism_domain{
                 room_ref, outside_ref, "instance", "storey", {cell_frame.lattice, {}, room_rings}, 0.0F, 2.0F}});
    if (scene == "opening")
        target.records.push_back({"opening", map::horizontal_opening{floor_key, opening_slots}});
    if (scene == "portal") {
        target.records.push_back(
            {"band", map::boundary_chain{map::chain_kind::surface_edge, floor_key, band_vertices}});
        target.records.push_back(
            {"portal", map::cave_portal{outside_ref, room_ref, portal_vertices, {"band", floor_key}, {}}});
    }
    if (scene == "link")
        target.records.push_back({"link", map::vertical_link{outside_ref, room_ref, {}, {}, {}}});
    if (scene == "seam")
        target.records.push_back({"seam", map::surface_seam{proof_edge, proof_edge, {}}});
}

map::surface_patch patch(map::patch_key_view key, std::string_view scene, std::int32_t side = 16,
                         map::surface_cell material = {1, 0, 0, 0, 0, 0}) {
    const auto width = static_cast<std::size_t>(side);
    const auto corners = (width + 1) * (width + 1);
    auto storage = std::make_unique<map::patch_storage>(*std::pmr::get_default_resource(), 1U << 20U);
    auto* heights = storage->allocate<std::int32_t>(corners);
    for (std::size_t z = 0; z <= width; ++z)
        for (std::size_t x = 0; x <= width; ++x) {
            auto value = 100;
            if (scene == "near-zero")
                value += static_cast<std::int32_t>(x);
            if ((scene == "reference-height" || scene == "search-band") && x > 5)
                value = 200;
            heights[z * (width + 1) + x] = value;
        }
    const auto count = width * width;
    auto* cells = storage->allocate<map::surface_cell>(count);
    std::fill_n(cells, count, material);
    if (scene == "fallback")
        cells[5 * width + 5].flags = map::cell_no_draw;
    const auto words = (count + 63) / 64;
    auto* presence = storage->allocate<std::uint64_t>(words);
    std::fill_n(presence, words, UINT64_MAX);
    if (count % 64 != 0)
        presence[words - 1] = (std::uint64_t{1} << (count % 64)) - 1;
    storage->view = {key, {0, 0, side, side}, {heights, corners}, {cells, count}, {presence, words}, {}, {}, {}};
    if (key == floor_key)
        add_records(*storage, scene);
    return map::patch_storage::finish(std::move(storage));
}

struct world_paint_fixture {
    static constexpr map::patch_key_view first{"paint-floor", 0, 0};
    static constexpr map::patch_key_view second{"paint-floor", 1, 0};
    const map::effective_surface source{
        {"world-paint", cell_frame, static_cast<std::uint8_t>(map::surface_role::paint_override)},
        {},
        {},
        first.surface_id};
    const map::surface_patch paint = patch({source.ground.id, 0, 0}, {}, 1, {2, 0, 0, 0, 0, 0});

    [[nodiscard]] static map::ground_shape floor(map::patch_key_view key) {
        const auto document = patch(key, {}, 1);
        const auto validated = map::validate_ground({key.surface_id, cell_frame}, document);
        const auto* ground = std::get_if<map::validated_ground>(&validated);
        REQUIRE(ground != nullptr);
        auto compiled = map::compile_ground(*ground);
        auto* shape = std::get_if<map::ground_shape>(&compiled);
        REQUIRE(shape != nullptr);
        return std::move(*shape);
    }

    [[nodiscard]] std::array<map::paint_coverage, 2> apply(map::plant_world_paint& work,
                                                           const map::ground_shape_view& target) const {
        REQUIRE(target.paint.size() == 2);
        auto output = std::array{target.paint[0], target.paint[1]};
        REQUIRE(work.apply(target, source, paint, output) == map::plant_status::complete);
        return output;
    }
};

foliage::binding binding(std::string_view scene) {
    using enum foliage::support_kind;
    if (scene == "reference-height")
        return {space, outside_ref.id, 1.5F, 2.0F, 2.0F};
    if (scene == "search-band")
        return {space, outside_ref.id, 0.75F, 0.0F, 0.5F};
    if (scene == "seam" || scene == "space-without-footprint" || scene == "constant-space")
        return {space, outside_ref.id, 0.0F, 1.0F, 2.0F};
    return {surface, floor_key.surface_id};
}

struct proof_scene {
    explicit proof_scene(std::string_view scene) {
        map::ground_frame frame = cell_frame;
        if (scene == "half-metre")
            frame.lattice.cell_unit_metres = {1, 2};
        if (scene == "fallback")
            frame = map::imported_metre_centimetre;
        surfaces.push_back({{floor_key.surface_id, frame, 0,
                             static_cast<std::uint8_t>(scene == "fallback" ? map::presence_policy::legacy_tile_world
                                                                           : map::presence_policy::native)},
                            {},
                            {}});
        if (scene == "posed")
            surfaces.front().pose = map::space_pose{0.0, 0.0, 0.0, 0.0, 1.0};
        patches.reserve(2);
        patches.push_back(patch(floor_key, scene));
        if (scene == "other-floor" || scene == "other-unit" || scene == "other-rows" || scene == "unavailable" ||
            scene == "unprepared-other-floor" || scene.starts_with("other-lattice")) {
            frame = cell_frame;
            if (scene == "other-unit")
                frame.lattice.cell_unit_metres = {2, 1};
            if (scene == "other-rows")
                frame.lattice.rows = map::row_direction::negative_z;
            surfaces.push_back({{"other", frame}, {}, {}});
            if (scene.starts_with("other-lattice"))
                surfaces.back().pose = map::space_pose{scene.ends_with("-clear") ? 20.0 : -0.5, 0, 0.625, 0.125, 1};
            patches.push_back(patch({"other", 0, 0}, "constant"));
        }
        if (scene == "indoor-span")
            surfaces.push_back({{"ceiling", cell_frame, 1}, map::space_indoor_span{"inside", room_ref, 1, 2, {}}, {}});
        for (const auto& authored : patches) {
            if (scene == "unavailable" && authored.data().key.surface_id == "other") {
                reads.push_back({authored.data().key, map::surface_patch_status::missing, nullptr, {}});
                unavailable.push_back({"patch", authored.data().key, map::surface_patch_status::missing});
            } else
                reads.push_back({authored.data().key, map::surface_patch_status::present, &authored, {}});
            for (const auto& record : authored.data().records)
                records.push_back({{record.id, authored.data().key},
                                   scene == "posed-room-clear" && record.id == "prism"
                                       ? std::optional{map::space_pose{1, 0, 0, 0, 1}}
                                       : std::nullopt});
        }
        view.surfaces = surfaces;
        view.reads = reads;
        view.records = records;
        view.lists_every_surface = true;
        view.has_effective_context =
            scene == "posed" || scene.starts_with("other-lattice") || scene == "posed-room-clear";
        view.unavailable = unavailable;
        if (!unavailable.empty())
            view.status = map::space_acquire_status::incomplete;
        view.scope.minimum = {scene == "near-zero" ? -1.0F : 0.0F,
                              scene == "other-rows" || scene == "fallback" ? -64.0F : 0.0F};
        view.scope.maximum = {scene == "other-unit" ? 128.0F : 64.0F, 64.0F};
        if (scene == "acquired-edge")
            view.scope.maximum = {5.5F, 16.0F};
    }

    map::map_effective_view view{};
    std::vector<map::effective_surface> surfaces;
    std::vector<map::surface_patch> patches;
    std::vector<map::space_patch_read> reads;
    std::vector<map::space_record_read> records;
    std::vector<map::space_unavailable> unavailable;
};

map::exact_value exact(std::int64_t integer) {
    map::exact_value result;
    REQUIRE(map::exact_value::make(integer, 1, result) == map::exact_status::ok);
    return result;
}

int check_case(std::string_view name) {
    const khaoz::fp::FpScope fp;
    if (name == "minimum-coordinate") {
        constexpr auto min = std::numeric_limits<std::int64_t>::min();
        const auto left = exact(min), right = exact(min + 1), low = exact(1), high = exact(2);
        const map::plant_exact_rect area{{left, low}, {right, high}};
        const std::array<map::exact_point, 4> points{
            {{left, low, low}, {right, high, low}, {left, low, high}, {right, high, high}}};
        constexpr std::array<map::ground_face, 2> faces{{{0, 1, 3, {}, 0, 0, 0}, {0, 3, 2, {}, 0, 0, 1}}};
        map::ground_shape_view shape{};
        shape.exact = points;
        return static_cast<int>(map::plant_proof_heights(shape, faces, area, 100) ? map::plant_cell_check::constant
                                                                                  : map::plant_cell_check::faces);
    }

    const proof_scene made(name);
    const auto x = name == "near-zero" ? 0 : 5;
    constexpr auto z = 5;
    const auto slot = map::slot_cell(x, z);
    std::vector<map::membership_bound_request> demands;
    if (name != "posed")
        for (std::size_t i = 0; i < made.reads.size(); ++i)
            if (made.reads[i].status == map::surface_patch_status::present &&
                (name != "unprepared-other-floor" || made.reads[i].key == floor_key))
                demands.push_back({{i, slot}, {}});
    const auto bound = map::membership_bound_context::prepare(made.view, demands, {32, 128});
    REQUIRE(std::holds_alternative<map::membership_bound_context>(bound));
    const auto& context = std::get<map::membership_bound_context>(bound);
    const map::membership_cold_view input(made.view);
    map::exact_value cutoff;
    REQUIRE(map::exact_value::make(11, 2, cutoff) == map::exact_status::ok);
    const auto proof =
        map::plant_cell_proof::create(fp, input, context, made.surfaces.front(), binding(name),
                                      {{name == "window-edge" ? cutoff : exact(0), exact(0)}, {exact(15), exact(15)}});
    if (!proof)
        return -1;
    return static_cast<int>(proof->check({{x, z}, floor_key, static_cast<std::uint16_t>(slot), name == "fallback"}));
}

std::array<std::uint32_t, 5> point_bits(const map::plant_surface_point& point) {
    const auto bits = [](float value) { return std::bit_cast<std::uint32_t>(value); };
    return {bits(point.height), bits(point.density), bits(point.normal.x), bits(point.normal.y), bits(point.normal.z)};
}

void equal_point(const map::plant_surface_point& seen, const map::plant_surface_point& expected) {
    CHECK(seen.status == expected.status);
    CHECK(seen.reason == expected.reason);
    CHECK(seen.owner == expected.owner);
    CHECK(seen.space == expected.space);
    CHECK(seen.material == expected.material);
    CHECK(point_bits(seen) == point_bits(expected));
    REQUIRE(seen.face.has_value() == expected.face.has_value());
    if (seen.face && expected.face) {
        CHECK(seen.face->patch == expected.face->patch);
        CHECK(seen.face->slot_cell == expected.face->slot_cell);
        CHECK(seen.face->parent == expected.face->parent);
        CHECK(seen.face->child == expected.face->child);
    }
}

std::string sample_case(std::string_view name) {
    const khaoz::fp::FpScope fp;
    const proof_scene made(name);
    foliage::layer layer{};
    layer.support = binding(name);
    layer.origin_x = name == "near-zero" ? 0.0F : 4.0F;
    layer.origin_z = 4.0F;
    layer.cell_size = 0.125F;
    layer.width = layer.depth = 32;
    layer.spacing = 0.5F;
    layer.scale_min = layer.scale_max = 1.0F;
    layer.materials = {{1, "ground", foliage::material_kind::ordinary}};
    layer.sampling = {"legacy-tile", 1, 0.0F};
    layer.chunks.push_back({{0, 0}, {}, 0});
    foliage::density density;
    density.fill(std::byte{255});
    const std::array<const foliage::density*, 1> resident{&density};
    const std::array declared{floor_key.surface_id};
    map::plant_chunk_view chunk{{.blockers = 0, .masks = 0}};
    chunk.effective = &made.view;
    chunk.layer = &layer;
    chunk.densities = resident;
    chunk.declared_floors = declared;
    const auto cached = map::plant_ground::prepare(fp, chunk);
    const auto uncached = map::plant_ground::prepare(fp, chunk, false);
    REQUIRE(std::holds_alternative<map::plant_ground>(cached));
    REQUIRE(std::holds_alternative<map::plant_ground>(uncached));
    map::float_xz start{5.25F, 5.625F};
    map::float_xz end{5.75F, 5.625F};
    if (name == "window-edge") {
        start = {8.0F, 5.25F};
        end = {8.0F, 5.75F};
    }
    if (name == "search-band") {
        start = {5.125F, 5.75F};
        end = {5.75F, 5.75F};
    }
    if (name == "near-zero") {
        start = {0.25F, 5.25F};
        end = {std::ldexp(1.0F, -61), 5.25F};
    }
    map::plant_worker worker, exact_worker;
    map::plant_cell_metrics metrics;
    worker.cell_metrics = &metrics;
    const auto& actual = std::get<map::plant_ground>(cached);
    const auto& expected = std::get<map::plant_ground>(uncached);
    const auto first = actual.sample(fp, start.x, start.z, worker);
    const auto second = actual.sample(fp, end.x, end.z, worker);
    if (name == "constant-space")
        CHECK(second.space == std::optional<std::string_view>{outside_ref.id});
    equal_point(first, expected.sample(fp, start.x, start.z, exact_worker));
    equal_point(second, expected.sample(fp, end.x, end.z, exact_worker));
    return std::string(name) + "\t" + std::to_string(static_cast<int>(first.status)) + "\t" +
           std::to_string(static_cast<int>(second.status)) + "\t" + std::to_string(metrics.hits);
}

void acquired_edge() {
    const khaoz::fp::FpScope fp;
    const proof_scene made("acquired-edge");
    foliage::layer layer{};
    layer.support = binding("acquired-edge");
    map::plant_chunk_view chunk{{.blockers = 0, .masks = 0}};
    chunk.effective = &made.view;
    chunk.layer = &layer;
    const map::plant_exact_rect window{{exact(4), exact(4)}, {exact(8), exact(8)}};
    const auto prepared = map::plant_space::prepare(fp, chunk, window.minimum, window.maximum, 1024);
    REQUIRE(std::holds_alternative<map::plant_space>(prepared));
    const auto& space = std::get<map::plant_space>(prepared);
    auto proof = space.cell_proof(fp, made.surfaces.front(), layer.support, window);
    if (!proof) {
        FAIL("the fixture's cell proof was not constructed");
        return;
    }
    const map::plant_cell_cache cache(std::move(*proof), 1);
    const map::plant_proof_cell cell{{5, 5}, floor_key, static_cast<std::uint16_t>(map::slot_cell(5, 5)), false};
    map::plant_cell_metrics metrics;
    map::plant_worker worker;
    worker.cell_metrics = &metrics;
    const auto at = [&](float x) {
        map::exact_xz point{{}, {}};
        REQUIRE(map::exact_value::from_single(x, point.x) == map::exact_status::ok);
        REQUIRE(map::exact_value::make(21, 4, point.z) == map::exact_status::ok);
        return space.occupied(fp, point, 1.0F, worker, cache.read(0, cell)).status;
    };
    const auto infinity = std::numeric_limits<float>::infinity();
    CHECK(at(std::nextafter(5.5F, -infinity)) == map::plant_status::complete);
    CHECK(at(5.5F) == map::plant_status::complete);
    CHECK(at(std::nextafter(5.5F, infinity)) == map::plant_status::unavailable);
    CHECK(metrics.hits == 0);
}

} // namespace

TEST_SUITE("map_plants") {
    TEST_CASE("world paint compiles each retained source once and clips each target") {
        const world_paint_fixture fixture;
        const auto first = world_paint_fixture::floor(world_paint_fixture::first);
        const auto second = world_paint_fixture::floor(world_paint_fixture::second);
        const auto run = [&](bool cache, std::optional<std::int64_t> bytes) {
            map::scene_acquisition_limits limits;
            limits.demand.prepared_bytes = bytes.value_or(0);
            map::scene_acquisition_admission admission(limits);
            std::size_t compiles = 0;
            map::plant_world_paint work(bytes ? &admission : nullptr, cache, &compiles);
            const auto a = fixture.apply(work, first.data()), b = fixture.apply(work, second.data());
            const auto material = [](const auto& row) {
                return std::tuple{row.underlay, row.overlay, row.overlay_covers, row.feather};
            };
            return std::tuple{compiles, admission.counts().prepared_faces,
                              std::array{material(a[0]), material(a[1]), material(b[0]), material(b[1])}};
        };
        const auto allowance = map::scene_acquisition_limits{}.demand.prepared_bytes;
        const auto [exact_compiles, exact_faces, exact] = run(false, allowance);
        const auto [shared_compiles, shared_faces, shared] = run(true, allowance);
        const auto [tight_compiles, tight_faces, tight] = run(true, 0);
        const auto [unfunded_compiles, unfunded_faces, unfunded] = run(true, std::nullopt);
        CHECK(exact_compiles == 2);
        CHECK(shared_compiles == 1);
        CHECK(tight_compiles == exact_compiles);
        CHECK(unfunded_compiles == exact_compiles);
        CHECK(exact_faces == 4);
        CHECK(shared_faces == exact_faces);
        CHECK(tight_faces == exact_faces);
        CHECK(unfunded_faces == 0);
        CHECK(std::get<0>(exact[0]) == 2);
        CHECK(std::get<0>(exact[2]) == 1);
        CHECK(shared == exact);
        CHECK(tight == exact);
        CHECK(unfunded == exact);
    }

    TEST_CASE("a second world paint use charges its faces before applying") {
        const world_paint_fixture fixture;
        const auto first = world_paint_fixture::floor(world_paint_fixture::first);
        const auto second = world_paint_fixture::floor(world_paint_fixture::second);
        for (const bool cache : {false, true}) {
            CAPTURE(cache);
            map::scene_acquisition_limits limits;
            limits.prepared_faces = 2;
            map::scene_acquisition_admission admission(limits);
            map::plant_world_paint work(&admission, cache, nullptr);
            const auto applied = fixture.apply(work, first.data());
            CHECK(applied.front().underlay == 2);
            std::array<map::paint_coverage, 2> output{};
            std::optional<map::refusal> refusal;
            try {
                static_cast<void>(work.apply(second.data(), fixture.source, fixture.paint, output));
            } catch (const map::refusal_error& error) {
                refusal = error.detail;
            }
            REQUIRE(refusal.has_value());
            const auto& detail = map::filled(refusal);
            CHECK(detail.budget().view() == "MaxPreparedFaces");
            CHECK(detail.actual_count() == 4);
            CHECK(detail.limit() == 2);
            CHECK(admission.counts().prepared_faces == 2);
        }
    }

    TEST_CASE("unit cell proof has the managed outcome for each trap") {
        std::ifstream fixture("fixtures/map/plant-cell-traps.tsv");
        REQUIRE(fixture.is_open());
        std::string row;
        REQUIRE(std::getline(fixture, row));
        for (const auto name : proof_scenes) {
            INFO(name);
            REQUIRE(std::getline(fixture, row));
            if (row.ends_with('\r'))
                row.pop_back();
            CHECK(row == std::string(name) + "\t" + std::to_string(check_case(name)));
        }
        CHECK(!std::getline(fixture, row));
    }

    TEST_CASE("continued points agree with the managed cell proof and the exact path") {
        std::ifstream fixture("fixtures/map/plant-cell-points.tsv");
        REQUIRE(fixture.is_open());
        std::string row;
        REQUIRE(std::getline(fixture, row));
        for (const auto name :
             {"constant", "constant-space", "search-band", "window-edge", "near-zero", "other-floor"}) {
            INFO(std::string_view{name});
            REQUIRE(std::getline(fixture, row));
            if (row.ends_with('\r'))
                row.pop_back();
            CHECK(row == sample_case(name));
        }
        CHECK(!std::getline(fixture, row));
        acquired_edge();
    }
}
