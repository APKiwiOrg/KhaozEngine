#include "map_prepared_space_fixture.hpp"
#include "worlddata/map/membership_work_limit.hpp"

#include "common/fp_scope.hpp"
#include "map_ground_trace.hpp"
#include "worlddata/map/int128.hpp"
#include "worlddata/map/map_text.hpp"
#include "worlddata/map/patch_storage.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/space_geometry.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cstdint>
#include <memory>
#include <memory_resource>
#include <numbers>

namespace map_space_tests {
namespace {

// The fixture changes values in storage that it made itself.
template <typename T> T* writable(const T* values) {
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-const-cast)
    return const_cast<T*>(values);
}

// NOLINTBEGIN(bugprone-easily-swappable-parameters): test settings, in the order of the C# fixture's.
std::unique_ptr<map::patch_storage> patch_of(map::patch_key_view key, int column, int row, int height, bool legacy,
                                             bool opening, std::size_t input_size = 4096, int indoor = 2) {
    // NOLINTEND(bugprone-easily-swappable-parameters)
    auto storage = std::make_unique<map::patch_storage>(*std::pmr::get_default_resource(), input_size);
    auto* heights = storage->allocate<std::int32_t>(12);
    for (int i = 0; i < 12; ++i)
        heights[i] = height + i * 7 % 17;
    auto* cells = storage->allocate<map::surface_cell>(6);
    for (int i = 0; i < 6; ++i)
        cells[i] = {static_cast<std::uint16_t>(legacy && i == 1 ? 0 : 1),
                    0,
                    0,
                    0,
                    static_cast<std::uint8_t>(i == indoor && key.surface_id == "floor" ? 2 : 0),
                    0};
    auto* presence = storage->allocate<std::uint64_t>(1);
    *presence = opening ? 61 : 63;
    storage->view = {key, {column, row, 3, 2}, {heights, 12}, {cells, 6}, {presence, 1}, {}, {}, {}};
    return storage;
}

std::unique_ptr<map::patch_storage> dense_indoor_patch(map::patch_key_view key) {
    constexpr std::size_t side = 64, cells = side * side, corners = (side + 1) * (side + 1);
    auto storage = std::make_unique<map::patch_storage>(*std::pmr::get_default_resource(), std::size_t{1} << 18U);
    auto* heights = storage->allocate<std::int32_t>(corners);
    auto* rows = storage->allocate<map::surface_cell>(cells);
    auto* presence = storage->allocate<std::uint64_t>(cells / 64);
    std::fill_n(heights, corners, 320);
    std::fill_n(rows, cells, map::surface_cell{1, 0, 0, 0, 2, 0});
    std::fill_n(presence, cells / 64, ~std::uint64_t{0});
    storage->view = {key, {0, 0, 64, 64}, {heights, corners}, {rows, cells}, {presence, cells / 64}, {}, {}, {}};
    return storage;
}

enum class crowd_size : std::uint8_t { full, at_limit, above_limit };

// A checkerboard isolates edges so the fixture controls each cell's face count.
std::unique_ptr<map::patch_storage> crowded_patch(map::patch_key_view key, int bad, crowd_size size) {
    constexpr int width = 40, depth = 16, count = width * depth;
    auto storage = std::make_unique<map::patch_storage>(*std::pmr::get_default_resource(), std::size_t{1} << 20U);
    auto* heights = storage->allocate<std::int32_t>(std::size_t{width + 1} * std::size_t{depth + 1});
    std::fill_n(heights, (width + 1) * (depth + 1), 0);
    auto* cells = storage->allocate<map::surface_cell>(count);
    auto* edges = storage->allocate<map::edge_subdivision>(std::size_t{4} * count);
    auto* presence = storage->allocate<std::uint64_t>(count / 64);
    std::fill_n(presence, count / 64, std::uint64_t{0});
    std::size_t listed = 0;
    int present = 0;
    for (int i = 0; i < count; ++i) {
        cells[i] = {1, 0, 0, 0, static_cast<std::uint8_t>(i == bad ? 8 : 0), 0};
        if ((i % width + i / width) % 2 != 0)
            continue;
        const auto ordinal = present++;
        if (size != crowd_size::full && ordinal > 254)
            continue;
        presence[i / 64] |= std::uint64_t{1} << static_cast<unsigned>(i % 64);
        if (size != crowd_size::full && ordinal == 254) {
            edges[listed++] = {i % width, i / width, 0, 2};
        } else {
            for (int edge = 0; edge < 4; ++edge)
                edges[listed++] = {i % width, i / width, static_cast<std::uint8_t>(edge),
                                   size == crowd_size::at_limit && ordinal == 0 && edge == 0 ? 63 : 64};
        }
    }
    storage->view = {key,
                     {0, 0, width, depth},
                     {heights, std::size_t{width + 1} * std::size_t{depth + 1}},
                     {cells, std::size_t{count}},
                     {presence, std::size_t{count / 64}},
                     {},
                     {edges, listed},
                     {}};
    return storage;
}

} // namespace

std::string refusal_row(const map::space_refusal& error) {
    auto row = map_ground_tests::refused(error.detail);
    const auto text = [&](std::string_view field, std::optional<std::string_view> value) {
        if (value)
            row.append("|").append(field).append("=").append(map_ground_tests::hex(*value));
    };
    text("space_id", error.space_id);
    text("related_record_id", error.related_record_id);
    text("expected_record_type", error.expected_record_type);
    if (error.patch_status)
        row.append("|patch_status=").append(std::to_string(static_cast<int>(*error.patch_status)));
    if (error.refinement_status)
        row.append("|refinement_status=").append(std::to_string(static_cast<int>(*error.refinement_status)));
    if (error.arithmetic_cause)
        row.append("|arithmetic");
    return row;
}

std::vector<map::effective_surface> with_datum(const map::map_effective_view& view, std::string_view surface) {
    std::vector<map::effective_surface> surfaces(view.surfaces.begin(), view.surfaces.end());
    for (auto& row : surfaces)
        row.ground.frame.datum = row.ground.id == surface ? 1 : 0;
    return surfaces;
}

prepared_fixture::prepared_fixture(int index, std::string_view fault, std::optional<map::space_query_limits> limits,
                                   bool posed, bool over_room_limit) {
    map_ground_tests::random_source dice(0x6d656d626572ULL, index);
    const auto x = static_cast<std::int64_t>(dice.below(129) - 64);
    const auto z = static_cast<std::int64_t>(dice.below(129) - 64);
    auto column = dice.below(57) + 2;
    const auto row = dice.below(57) + 2, drift = dice.below(31) - 15;
    // The footprint over a patch border sits at the last column, with flat ground on both sides.
    const bool wide = fault == "wide-border";
    if (wide)
        column = 61;
    const bool legacy = index % 4 == 0, room = index % 3 == 0;
    const bool face_miss = fault == "portal-over-face-miss";
    const bool opening = !legacy && index % 2 == 1 && !face_miss;
    const bool second_floor = fault == "seam-tie" || fault == "independent-tie";
    const bool other_ceiling = fault.starts_with("ceiling-other-");
    const bool ceiling_context_limit = fault == "ceiling-other-context-limit";
    const bool empty_lower = fault == "known-empty-lower";
    const auto frame =
        legacy ? map::imported_metre_centimetre
               : map::ground_frame{{index % 5 == 0 ? map::lattice_unit{3, 2} : map::lattice_unit{1, 1},
                                    {1, 100},
                                    index % 2 == 0 ? map::row_direction::positive_z : map::row_direction::negative_z}};
    const map::patch_key_view floor_key{"floor", x, z}, ceiling_key{"ceiling", x, z};
    const bool crowded = fault == "far-footprints";
    auto floor = patch_of(floor_key, column, row, 30 + drift, legacy, false,
                          crowded           ? std::size_t{1} << 20U
                          : over_room_limit ? 32768
                                            : 4096,
                          fault == "indoor-inside" ? 1 : 2);
    if (fault == "coverage-half-room" || fault == "coverage-parent-order")
        writable<map::surface_cell>(floor->view.cells.data())->topology = 1;
    if (fault == "floor-hole")
        *writable<std::uint64_t>(floor->view.presence.data()) = 62;
    const auto flatten = [](map::patch_storage& patch, int height) {
        std::fill_n(writable<std::int32_t>(patch.view.heights.data()), 12, height);
    };
    if (wide)
        flatten(*floor, 30);
    if (fault == "equal-floor" || fault == "borders")
        std::fill_n(writable<std::int32_t>(floor->view.heights.data()), 12, 100);
    auto ceiling = fault == "pose-byte-grid"
                       ? dense_indoor_patch(ceiling_key)
                       : patch_of(ceiling_key, column, row, 320 + drift, false, opening && fault != "present-opening");
    if (wide)
        flatten(*ceiling, 320);
    if (face_miss)
        std::fill_n(writable<map::surface_cell>(ceiling->view.cells.data()), 6, map::surface_cell{});
    const auto floor_ref = [floor_key](std::string_view id) { return map::record_ref{id, floor_key}; };
    const auto ceiling_ref = [ceiling_key](std::string_view id) { return map::record_ref{id, ceiling_key}; };
    const auto cave = floor_ref("a-cave"), outside = floor_ref("c-outside"), room_ref = floor_ref("d-room"),
               alias = floor_ref("b-alias");
    surfaces_[0] = {{"ceiling", frame, 1, static_cast<std::uint8_t>(face_miss)}, {}, {}};
    surfaces_[1] = {{"floor", frame, 0, static_cast<std::uint8_t>(legacy)}, {}, {}};
    if (fault == "pose-byte-grid")
        surfaces_[0].indoor = map::space_indoor_span{"inside-ceiling", cave, -4, 8, {}};
    if (index % 3 == 1 && !legacy)
        surfaces_[1].indoor = map::space_indoor_span{"span", cave, 3, 9, span_tags_};

    const auto lx = x * 64 + column, lz = z * 64 + row;
    const auto vertex = [&](int dx) { return map::lattice_vertex{"floor", {lx + dx, lz, 1}}; };
    interval_ = {vertex(0), vertex(1), vertex(2)};
    bottom_ = {map::chain_vertex{vertex(0), 25}, {vertex(1), 38}, {vertex(2), 25}, {}};
    const bool linked_floor = index % 2 == 0;
    if (linked_floor)
        for (auto& knot : bottom_)
            knot.height_units.reset();
    top_ = {map::chain_vertex{vertex(0), 210}, {vertex(2), 220}};
    const auto slot = row * 64 + column;
    footprint_slots_ = std::array{slot, slot + 1};
    opening_slots_ = {slot + 1};
    floor->records = {
        {"portal", map::cave_portal{cave, room && linked_floor ? room_ref : outside, interval_, floor_ref("bottom"),
                                    floor_ref("top")}},
        {cave.id,
         map::space_record{legacy ? map::space_kind::exterior : map::space_kind::cave, {}, {}, cave_tags_, {}, {}, {}}},
        {outside.id, map::space_record{map::space_kind::exterior, {}, {}, outside_tags_, {}, {}, {}}},
        {alias.id, map::space_record{map::space_kind::cave, {}, cave, {}, {}, {}, {}}},
        {"bottom",
         map::boundary_chain{linked_floor ? map::chain_kind::surface_edge : map::chain_kind::authored,
                             linked_floor ? std::optional{floor_key} : std::nullopt,
                             std::span<const map::chain_vertex>{bottom_}.first(fault == "short-band" ? 2 : 3)}},
        {"top", map::boundary_chain{map::chain_kind::authored, {}, top_}},
        {"footprint",
         map::space_footprint{
             fault == "missing-space" ? floor_ref("missing")
             : fault == "alias-chain" ? floor_ref("b-second")
             : legacy                 ? cave
                                      : alias,
             floor_key,
             footprint_slots_,
             {legacy ? map::bound_kind::legacy_exterior_v1 : map::bound_kind::support_floor,
              empty_lower ? "other-floor" : "floor",
              {}},
             legacy || fault == "coverage-half-room" ? map::bound_ref{map::bound_kind::open_top, {}, {}}
             : (fault == "opening-wrong-kind" || fault == "coverage-opening-wrong-kind")
                 ? map::bound_ref{map::bound_kind::horizontal_opening, "ceiling", cave}
             : (fault == "opening-missing" || fault == "coverage-opening-missing")
                 ? map::bound_ref{map::bound_kind::horizontal_opening, "ceiling", ceiling_ref("missing")}
             : (fault == "opening-unreferenced" || fault == "coverage-opening-unreferenced")
                 ? map::bound_ref{map::bound_kind::horizontal_opening, "ceiling", {}}
             : fault == "ceiling-named-opening"
                 ? map::bound_ref{map::bound_kind::ceiling, "ceiling", ceiling_ref("opening")}
             : fault == "ceiling-unknown-surface"
                 ? map::bound_ref{map::bound_kind::ceiling, "unknown", ceiling_ref("opening")}
             : other_ceiling ? map::bound_ref{map::bound_kind::ceiling, "other-ceiling", ceiling_ref("opening")}
             : fault == "ceiling-unnamed-opening" ? map::bound_ref{map::bound_kind::ceiling, {}, ceiling_ref("opening")}
             : opening ? map::bound_ref{map::bound_kind::horizontal_opening, {}, ceiling_ref("opening")}
                       : map::bound_ref{map::bound_kind::ceiling, "ceiling", {}}}},
    };
    if (fault.starts_with("coverage-opening-")) {
        auto& footprint = std::get<map::space_footprint>(floor->records.back().value);
        footprint.lower = footprint.upper;
        footprint.upper = {map::bound_kind::open_top, {}, {}};
    }
    const map::patch_key_view other_ceiling_key{"other-ceiling", x, z};
    const std::array ceiling_offsets{map::lattice_cell{0, 0}, map::lattice_cell{1, 0}, map::lattice_cell{2, 0},
                                     map::lattice_cell{0, 1}};
    if (ceiling_context_limit) {
        auto narrow_frame = frame;
        narrow_frame.lattice.cell_unit_metres = {1, 64};
        surfaces_[2] = {{other_ceiling_key.surface_id, narrow_frame, 1, 0}, {}, {}};
        for (std::size_t i = 0; i < ceiling_offsets.size(); ++i) {
            const auto at = ceiling_offsets[i];
            const map::patch_key_view key{other_ceiling_key.surface_id, lx + at.x, lz + at.z};
            patches_[i + 2] = map::patch_storage::finish(patch_of(key, 32, 32, 110 + drift, false, false));
        }
    } else if (other_ceiling) {
        const bool paint = fault == "ceiling-other-paint";
        surfaces_[2] = {{other_ceiling_key.surface_id, frame, static_cast<std::uint8_t>(paint ? 2 : 1), 0}, {}, {}};
        const auto other_row = fault == "ceiling-other-empty" ? row + 2 : row;
        auto patch = patch_of(other_ceiling_key, column, other_row, 110 + drift, false, false);
        if (paint)
            writable(patch->view.cells.data())[5].flags = map::cell_no_draw;
        patches_[2] = map::patch_storage::finish(std::move(patch));
    }
    if (empty_lower)
        surfaces_[2] = {{"other-floor", frame, 0, 0}, {}, {}};
    const map::patch_key_view peer_key{"peer-floor", x, z};
    if (second_floor) {
        auto peer = patch_of(peer_key, column, row, 30 + drift, false, false);
        surfaces_[2] = {{"peer-floor", frame, 0, 0}, {}, {}};
        auto peer_footprint = std::get<map::space_footprint>(floor->records.back().value);
        peer_footprint.lattice = peer_key;
        peer_footprint.lower = {map::bound_kind::support_floor, "peer-floor", {}};
        peer->records.push_back({"peer-footprint", peer_footprint});
        if (fault == "seam-tie") {
            const auto peer_at = [&](int dx) { return map::lattice_vertex{"peer-floor", vertex(dx).address}; };
            seam_vertices_ = {map::vertex_pair{vertex(0), peer_at(0)}, {vertex(2), peer_at(2)}};
            floor->records.push_back({"floor-seam", map::surface_seam{{floor_key, vertex(0), vertex(2)},
                                                                      {peer_key, peer_at(0), peer_at(2)},
                                                                      seam_vertices_}});
        }
        patches_[2] = map::patch_storage::finish(std::move(peer));
    }
    const bool face_limit = fault.starts_with("face-limit");
    const bool crowded_cells = face_limit || fault == "crowded-then-bad" || fault == "bad-then-crowded";
    const map::patch_key_view crowd_key{"floor", x + 1, z};
    if (crowded_cells) {
        const int bad = fault == "bad-then-crowded" ? 0 : fault.ends_with("then-bad") ? 639 : -1;
        const auto size = !face_limit                                        ? crowd_size::full
                          : fault.find("plus-one") == std::string_view::npos ? crowd_size::at_limit
                                                                             : crowd_size::above_limit;
        patches_[2] = map::patch_storage::finish(crowded_patch(crowd_key, bad, size));
    }
    const map::patch_key_view next_floor{"floor", x + 1, z}, next_ceiling{"ceiling", x + 1, z},
        far_floor{"floor", x + 5, z};
    const bool far = fault.starts_with("far-") && fault != "far-footprints";
    std::unique_ptr<map::patch_storage> beyond, above;
    if (wide) {
        beyond = patch_of(next_floor, 0, row, 30, false, false);
        flatten(*beyond, 30);
        above = patch_of(next_ceiling, 0, row, 320, false, false);
        flatten(*above, 320);
        surfaces_[2] = {{"wide", {{{5, 1}, frame.lattice.height_unit_metres, frame.lattice.rows}}, 0, 0}, {}, {}};
        const auto down = [](std::int64_t value, std::int64_t size) {
            return value / size - (value % size < 0 ? 1 : 0);
        };
        const auto wx = down(x * 64 + 63, 5), wz = down(lz, 5);
        const map::patch_key_view wide_key{"wide", down(wx, 64), down(wz, 64)};
        wide_slots_ = {static_cast<std::int32_t>((wz - 64 * wide_key.slot_z) * 64 + wx - 64 * wide_key.slot_x)};
        auto& footprint = std::get<map::space_footprint>(
            std::ranges::find(floor->records, std::string_view{"footprint"}, &map::topology_record::id)->value);
        footprint.lattice = wide_key;
        footprint.slot_cells = wide_slots_;
    }
    if (far)
        beyond = patch_of(far_floor, column, row, 30 + drift, false, false);
    if (fault == "vertical-portal" || fault == "vertical-opening") {
        const auto upper = floor_ref("f-upper");
        floor->records.push_back({upper.id, map::space_record{map::space_kind::cave, {}, {}, {}, {}, {}, {}}});
        link_openings_ = {ceiling_ref("opening")};
        link_portals_ = {floor_ref("portal")};
        floor->records.push_back(
            {"link", map::vertical_link{upper,
                                        cave,
                                        std::span{link_openings_}.first(fault == "vertical-opening" ? 1 : 0),
                                        std::span{link_portals_}.first(fault == "vertical-portal" ? 1 : 0),
                                        {}}});
    }
    if (fault == "reused-bands") {
        auto duplicate = *std::ranges::find(floor->records, std::string_view{"portal"}, &map::topology_record::id);
        duplicate.id = "second-portal";
        floor->records.push_back(duplicate);
    }
    if (fault == "competing") {
        auto peer = floor->records.back();
        peer.id = "peer";
        std::get<map::space_footprint>(peer.value).space = outside;
        floor->records.push_back(peer);
    }
    if (fault == "alias-chain")
        floor->records.push_back({"b-second", map::space_record{map::space_kind::cave, {}, alias, {}, {}, {}, {}}});
    if (opening)
        ceiling->records.push_back({"opening", map::horizontal_opening{ceiling_key, opening_slots_}});
    if (room) {
        floor->records.push_back({room_ref.id, map::space_record{map::space_kind::room, cave, {}, {}, {}, {}, {}}});
        room_rect_[0] = {lx, lz, lx + (fault == "coverage-outside" ? 3 : 1), lz + 1};
        const auto make_ring = [&](std::size_t i, std::initializer_list<std::pair<int, int>> corners) {
            for (const auto& [dx, dz] : corners) {
                const auto vx = 4 * lx + dx, vz = 4 * lz + dz;
                const auto common = map::gcd(map::int128{vx}.absolute(), map::int128{vz}.absolute());
                const auto divisor = static_cast<std::int64_t>(map::gcd(common, map::uint128::from(4)).low);
                ring_vertices_[i].push_back({vx / divisor, vz / divisor, static_cast<std::int32_t>(4 / divisor)});
            }
            rings_[i] = ring_vertices_[i];
        };
        const auto strip = [&](std::size_t i, int min_x, int min_z, int max_x, int max_z) {
            make_ring(i, {{min_x, min_z}, {max_x, min_z}, {max_x, max_z}, {min_x, max_z}});
        };
        std::size_t ring_count = 0;
        bool rectangle = true;
        if (fault == "pair-capacity") {
            long_ring_.resize(4097, {lx, lz, 1});
            rings_[0] = long_ring_;
            ring_count = 1;
        } else if (fault == "concave-room" || fault == "pose-prism-later-record") {
            make_ring(0, {{0, 0}, {4, 0}, {4, 4}, {2, 2}, {0, 4}});
            ring_count = 1;
            rectangle = false;
        } else if (fault == "coverage-half-room") {
            make_ring(0, {{0, 0}, {4, 0}, {4, 4}});
            ring_count = 1;
            rectangle = false;
        } else if (fault == "room-hole") {
            strip(0, 0, 0, 4, 1);
            strip(1, 0, 3, 4, 4);
            strip(2, 0, 1, 1, 3);
            strip(3, 3, 1, 4, 3);
            ring_count = 4;
            rectangle = false;
        } else if (fault == "self-cross-room") {
            make_ring(0, {{0, 0}, {4, 4}, {4, 0}, {0, 4}});
            ring_count = 1;
            rectangle = false;
        }
        auto rectangles = std::span<const map::water_rect>{room_rect_}.first(rectangle ? 1 : 0);
        auto rings = std::span<const map::water_ring>{rings_}.first(ring_count);
        constexpr static std::array ordered_rects{map::water_rect{0, 0, 1, 1}, map::water_rect{6, 6, 10, 10}};
        constexpr static std::array malformed_rects{map::water_rect{6, 6, 10, 10}, map::water_rect{0, 0, 0, 1}};
        constexpr static std::array ordered_vertices{map::lattice_address{0, 0, 1}, map::lattice_address{1, 0, 1},
                                                     map::lattice_address{3, 1, 1}, map::lattice_address{8, 4, 1},
                                                     map::lattice_address{0, 4, 1}};
        constexpr static std::array ordered_rings{map::water_ring{ordered_vertices}};
        auto domain_frame = frame.lattice;
        if (fault == "pose-prism-edge-order" || fault == "pose-prism-world-order" ||
            fault == "pose-prism-local-order") {
            domain_frame = {{1, 1}, {1, 1}, map::row_direction::positive_z};
            if (fault == "pose-prism-edge-order") {
                rectangles = {};
                rings = ordered_rings;
            } else {
                rectangles = fault == "pose-prism-local-order" ? malformed_rects : ordered_rects;
            }
        }
        const bool short_room = fault == "prism-height-local" || fault == "pose-prism-height";
        const bool below_parent = fault == "coverage-separation";
        floor->records.push_back(
            {"room-prism", map::prism_domain{room_ref,
                                             fault == "wrong-parent"  ? outside
                                             : fault == "prism-cycle" ? floor_ref("g-alias")
                                                                      : cave,
                                             fault == "null-instance" ? std::optional<std::string_view>{}
                                                                      : std::optional<std::string_view>{""},
                                             fault == "missing-storey" ? "missing" : "storey",
                                             {domain_frame, rectangles, rings},
                                             below_parent                 ? -2.0F
                                             : short_room                 ? 0.0F
                                             : fault == "prism-precision" ? 1e-25F
                                                                          : 1.0F,
                                             below_parent                       ? -1.0F
                                             : short_room                       ? 0x1p-22F
                                             : fault == "pose-prism-edge-order" ? 8.0F
                                                                                : 2.0F}});
        if (over_room_limit) {
            const auto original = std::get<map::prism_domain>(floor->records.back().value);
            floor->records.reserve(floor->records.size() + 2 * static_cast<std::size_t>(map::max_membership_rooms));
            for (std::int64_t i = 0; i < map::max_membership_rooms; ++i) {
                const auto extra = floor->intern("limited-room-" + std::to_string(i));
                floor->records.push_back({extra, map::space_record{map::space_kind::room, cave, {}, {}, {}, {}, {}}});
                auto prism = original;
                prism.space = floor_ref(extra);
                floor->records.push_back({floor->intern("limited-prism-" + std::to_string(i)), prism});
            }
        }
        const auto other_room = [&](std::string_view space, std::string_view prism, float top,
                                    std::optional<map::record_ref> alias_of) {
            floor->records.push_back({space, map::space_record{map::space_kind::room, cave, alias_of, {}, {}, {}, {}}});
            floor->records.push_back({prism, map::prism_domain{floor_ref(space),
                                                               cave,
                                                               "",
                                                               "storey",
                                                               {frame.lattice, {}, std::span{rings_}.subspan(1, 1)},
                                                               1.25F,
                                                               top}});
        };
        if (fault == "alias-twins" || fault == "twin-rooms")
            strip(1, 4, 1, 7, 3);
        if (fault == "alias-twins")
            other_room("g-room", "b-prism", 1.75F, room_ref);
        if (fault == "twin-rooms") {
            // The prism ids run against the space ids: the first prism belongs to the later room.
            other_room("e-room", "z-prism", 1.75F, {});
            other_room("f-room", "a-prism", 1.6F, {});
        }
        if (fault == "coverage-parent-order") {
            const auto peer = ceiling_ref("e-room");
            strip(1, 2, 0, 4, 1);
            ceiling->records.push_back(
                {peer.id, map::space_record{map::space_kind::room, cave, room_ref, {}, {}, {}, {}}});
            ceiling->records.push_back(
                {"z-prism",
                 map::prism_domain{
                     peer, cave, "", "storey", {frame.lattice, {}, std::span{rings_}.subspan(1, 1)}, 1.25F, 1.75F}});
            const auto inner = floor_ref("h-room");
            strip(2, 1, 1, 3, 3);
            floor->records.push_back(
                {inner.id, map::space_record{map::space_kind::room, room_ref, {}, {}, {}, {}, {}}});
            floor->records.push_back(
                {"a-inner-prism", map::prism_domain{inner,
                                                    room_ref,
                                                    "",
                                                    "storey",
                                                    {frame.lattice, {}, std::span{rings_}.subspan(2, 1)},
                                                    1.25F,
                                                    1.75F}});
        }
        if (fault == "nested-room" || fault == "nested-equal-room" || fault == "deep-rooms") {
            const auto inner = floor_ref("e-room");
            static constexpr std::array<std::string_view, 1> tags{"inner"};
            floor->records.push_back(
                {inner.id, map::space_record{map::space_kind::room, room_ref, {}, tags, {}, {}, {}}});
            strip(0, 1, 1, 3, 3);
            floor->records.push_back(
                {"inner-prism",
                 map::prism_domain{inner,
                                   room_ref,
                                   "",
                                   "storey",
                                   {frame.lattice, {}, std::span<const map::water_ring>{rings_}.first(1)},
                                   fault == "nested-equal-room" ? 1.0F : 1.25F,
                                   fault == "nested-equal-room" ? 2.0F : 1.75F}});
        }
    }
    if (fault == "pose-prism-later-record")
        floor->records.push_back(
            {"z-opening", map::horizontal_opening{floor_key, std::span{footprint_slots_}.first(1)}});
    const auto parent_of = [&](std::string_view id, map::record_ref parent) {
        auto parent_record = std::ranges::find(floor->records, id, &map::topology_record::id);
        std::get<map::space_record>(parent_record->value).parent = parent;
    };
    // The parent space is an alias of the room itself, so only the prisms go round.
    if (fault == "prism-cycle") {
        floor->records.push_back({"g-alias", map::space_record{map::space_kind::room, {}, room_ref, {}, {}, {}, {}}});
        parent_of(room_ref.id, floor_ref("g-alias"));
    }
    if (fault == "parent-cycle") {
        parent_of(cave.id, outside);
        parent_of(outside.id, cave);
    }
    if (fault == "broken-parent") {
        const auto self = floor_ref("b-self");
        floor->records.push_back(
            {self.id, map::space_record{map::space_kind::cave, floor_ref("missing"), self, {}, {}, {}, {}}});
        parent_of(cave.id, self);
    }
    if (fault == "child-cave") {
        const auto child = floor_ref("e-child");
        floor->records.push_back({child.id, map::space_record{map::space_kind::cave, cave, {}, {}, {}, {}, {}}});
        auto footprint = *std::ranges::find(floor->records, std::string_view{"footprint"}, &map::topology_record::id);
        footprint.id = "child-footprint";
        std::get<map::space_footprint>(footprint.value).space = child;
        floor->records.push_back(footprint);
    }
    const auto chain_of = [&](std::string_view id) -> map::boundary_chain& {
        return std::get<map::boundary_chain>(std::ranges::find(floor->records, id, &map::topology_record::id)->value);
    };
    if (fault == "chain-mid") {
        const map::lattice_vertex middle{"floor", {2 * lx + 1, 2 * lz, 2}};
        bottom_ = {bottom_[0], map::chain_vertex{middle, {}}, bottom_[1], bottom_[2]};
        chain_of("bottom").vertices = std::span{bottom_}.first(4);
    }
    if (fault == "chain-vertical") {
        bottom_[1] = bottom_[0];
        bottom_[1].height_units = 38;
    }
    if (fault == "chain-twice") {
        bottom_ = {bottom_[0], bottom_[0], bottom_[1], bottom_[2]};
        chain_of("bottom").vertices = std::span{bottom_}.first(4);
    }
    if (fault == "chain-twice-mid") {
        const map::lattice_vertex middle{"floor", {2 * lx + 1, 2 * lz, 2}};
        bottom_ = {bottom_[0], bottom_[0], map::chain_vertex{middle, {}}, bottom_[1], bottom_[2]};
        chain_of("bottom").vertices = bottom_;
    }
    if (fault == "chain-height")
        bottom_[1].height_units = 38;
    if (fault == "chain-top-height")
        top_[0].height_units.reset();
    if (fault == "chain-edge-unsourced") {
        bottom_[0].height_units = bottom_[2].height_units = 25;
        bottom_[1].height_units = 38;
        chain_of("bottom").source_patch.reset();
    }
    if (fault == "chain-other-surface")
        bottom_[1].vertex.surface_id = "ceiling";
    if (fault == "chain-authored-sourced")
        chain_of("bottom").kind = map::chain_kind::authored;
    if (crowded) {
        far_names_.reserve(far_footprints);
        for (std::size_t i = 0; i < far_footprints; ++i) {
            far_names_.push_back("far-" + std::to_string(i));
            auto footprint =
                *std::ranges::find(floor->records, std::string_view{"footprint"}, &map::topology_record::id);
            footprint.id = far_names_.back();
            std::get<map::space_footprint>(footprint.value).slot_cells = far_slots_;
            floor->records.push_back(footprint);
        }
    }
    if (linked_floor)
        std::ranges::reverse(floor->records);

    patches_[0] = map::patch_storage::finish(std::move(ceiling));
    patches_[1] = map::patch_storage::finish(std::move(floor));
    if (beyond)
        patches_[2] = map::patch_storage::finish(std::move(beyond));
    if (above)
        patches_[3] = map::patch_storage::finish(std::move(above));
    // Reads stand in key order, each beside the patch that holds it.
    std::size_t read_count = 0;
    const auto present = [&](map::patch_key_view key, std::size_t patch) {
        reads_[read_count++] = {key, map::surface_patch_status::present, &*patches_[patch], {}};
    };
    present(ceiling_key, 0);
    if (wide)
        present(next_ceiling, 3);
    present(floor_key, 1);
    if (wide || far)
        present(far ? far_floor : next_floor, 2);
    if (second_floor || crowded_cells)
        present(second_floor ? peer_key : crowd_key, 2);
    if (ceiling_context_limit) {
        for (std::size_t i = 0; i < ceiling_offsets.size(); ++i)
            present(patches_[i + 2]->data().key, i + 2);
    } else if (other_ceiling) {
        present(other_ceiling_key, 2);
    }
    for (std::size_t i = 0; i < read_count; ++i) {
        const auto digest = map::surface_patch_digest(*reads_[i].payload);
        REQUIRE(std::holds_alternative<khaoz::worlddata::digest256>(digest));
        digests_[i] = map::hex_text(std::get<khaoz::worlddata::digest256>(digest));
        reads_[i].digest = digests_[i];
    }
    for (std::size_t i = 0; i < read_count; ++i)
        for (const auto& record : reads_[i].payload->data().records)
            records_.push_back({{record.id, reads_[i].payload->data().key}, {}});
    std::ranges::sort(
        records_, [](const auto& a, const auto& b) { return map::compare_record_ref(a.reference, b.reference) < 0; });
    if (empty_lower)
        reads_[read_count++] = {{"other-floor", x, z}, map::surface_patch_status::known_empty, nullptr, {}};
    view.surfaces = std::span{surfaces_}.first(second_floor || wide || other_ceiling || empty_lower ? 3 : 2);
    view.reads = std::span{reads_}.first(read_count);
    view.records = records_;
    view.witness.complete = true;
    // A patch in another state has no payload. A far one changes nothing that the footprint needs.
    constexpr std::array<std::pair<std::string_view, map::surface_patch_status>, 5> states{{
        {"far-known-empty", map::surface_patch_status::known_empty},
        {"far-unloaded", map::surface_patch_status::unloaded},
        {"far-missing", map::surface_patch_status::missing},
        {"far-corrupt", map::surface_patch_status::corrupt},
        {"ceiling-corrupt", map::surface_patch_status::corrupt},
    }};
    for (const auto& [name, status] : states) {
        if (fault != name)
            continue;
        auto& read = reads_[far ? 2 : 0];
        read.status = status;
        read.payload = nullptr;
        read.digest = {};
        if (status != map::surface_patch_status::known_empty)
            view.status = map::space_acquire_status::incomplete;
    }
    if (posed || fault.starts_with("pose-")) {
        const khaoz::fp::FpScope scope;
        map::exact_xz pivot;
        REQUIRE(map::frame_world(frame, {lx, lz, 1}, pivot) == map::exact_status::ok);
        const auto about = [&](map::space_pose pose) {
            const auto [sine, cosine] = map::yaw_sin_cos(scope, pose.yaw_radians);
            const auto px = pivot.x.to_double(scope), pz = pivot.z.to_double(scope);
            const auto sx = px * pose.scale, sz = pz * pose.scale;
            pose.x = px - (cosine * sx + sine * sz);
            pose.z = pz - (-sine * sx + cosine * sz);
            return pose;
        };
        if (fault == "pose-legacy") {
            surfaces_[1].pose = about({0, 0.5, 0, std::numbers::pi / 2, 1.25});
        } else if (fault == "pose-cell-limit" || fault == "pose-cell-below") {
            surfaces_[0].pose = about({0, 3, 0, 0, (fault == "pose-cell-limit" ? 4.0 : 3.5) / map::pose_quantum});
        } else if (fault == "pose-ceiling-range") {
            surfaces_[0].pose = map::space_pose{0, 1'001'000, 0, 0, 1};
        } else if (fault != "pose-room" && !fault.starts_with("pose-prism-")) {
            surfaces_[1].pose = about({0, 0, 0, 0.125, 1.125});
            surfaces_[0].pose =
                fault == "pose-mixed" ? std::optional{about({0, 0.25, 0, -0.25, 0.875})} : surfaces_[1].pose;
        }
        if (posed || fault == "pose-room" || fault == "pose-record-namespace")
            for (auto& witness : records_)
                if (witness.reference.id == "room-prism")
                    witness.pose = about({0, 0.25, 0, -0.2, 0.75});
        if (fault.starts_with("pose-prism-"))
            for (auto& witness : records_)
                if (witness.reference.id == "room-prism")
                    witness.pose = fault == "pose-prism-height" ? map::space_pose{0, 0, 0, 0, 1}
                                   : fault == "pose-prism-later-record"
                                       ? map::space_pose{0.25, 0, 0.5, 0, 1}
                                       : map::space_pose{1'000'000 - 0x1p-20, 0, 0, 0, 0x1p-22};
    }
    const bool effective = room || limits || fault.starts_with("pose-") || fault == "parent-cycle" ||
                           fault == "broken-parent" || fault == "child-cave";
    view.has_effective_context = effective;
    if (limits)
        view.scope.limits = *limits;
    static constexpr std::array roles{map::surface_role::support_floor, map::surface_role::ceiling,
                                      map::surface_role::paint_override};
    view.scope.roles = roles;
    view.lists_every_surface = true;
    if (effective)
        view.building.storeys = storeys_;
    const std::int64_t shift = wide ? 4 : 0;
    for (std::size_t i = 0; i < centres.size(); ++i)
        REQUIRE(map::frame_world(frame, {2 * (lx + static_cast<std::int64_t>(i)) + shift + 1, 2 * lz + 1, 2},
                                 centres[i]) == map::exact_status::ok);
    for (std::size_t i = 0; i < portal_points.size(); ++i)
        REQUIRE(map::frame_world(frame, {2 * lx + shift + static_cast<std::int64_t>(i), 2 * lz, 2}, portal_points[i]) ==
                map::exact_status::ok);
    if (const auto pose = map::pose_for(surfaces_[1].pose)) {
        const khaoz::fp::FpScope scope;
        for (auto& point : portal_points)
            point = std::get<map::exact_xz>(pose->xz(scope, point));
        for (auto& point : centres)
            point = std::get<map::exact_xz>(pose->xz(scope, point));
    }
}

} // namespace map_space_tests
