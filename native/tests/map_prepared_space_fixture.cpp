#include "map_prepared_space_fixture.hpp"

#include "map_ground_trace.hpp"
#include "worlddata/map/map_text.hpp"
#include "worlddata/map/patch_storage.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <memory>
#include <memory_resource>

namespace map_space_tests {
namespace {

std::unique_ptr<map::patch_storage> patch_of(map::patch_key_view key, int column, int row, int height, bool legacy,
                                             bool opening) {
    auto storage = std::make_unique<map::patch_storage>(*std::pmr::get_default_resource(), 4096);
    auto* heights = storage->allocate<std::int32_t>(12);
    for (int i = 0; i < 12; ++i)
        heights[i] = height + i * 7 % 17;
    auto* cells = storage->allocate<map::surface_cell>(6);
    for (int i = 0; i < 6; ++i)
        cells[i] = {static_cast<std::uint16_t>(legacy && i == 1 ? 0 : 1),
                    0,
                    0,
                    0,
                    static_cast<std::uint8_t>(i == 2 && key.surface_id == "floor" ? 2 : 0),
                    0};
    auto* presence = storage->allocate<std::uint64_t>(1);
    *presence = opening ? 61 : 63;
    storage->view = {key, {column, row, 3, 2}, {heights, 12}, {cells, 6}, {presence, 1}, {}, {}, {}};
    return storage;
}

} // namespace

prepared_fixture::prepared_fixture(int index, std::string_view fault, std::optional<map::space_query_limits> limits) {
    map_ground_tests::random_source dice(0x6d656d626572ULL, index);
    const auto x = static_cast<std::int64_t>(dice.below(129) - 64);
    const auto z = static_cast<std::int64_t>(dice.below(129) - 64);
    const auto column = dice.below(57) + 2, row = dice.below(57) + 2, drift = dice.below(31) - 15;
    const bool legacy = index % 4 == 0, room = index % 3 == 0, opening = !legacy && index % 2 == 1;
    const auto frame =
        legacy ? map::imported_metre_centimetre
               : map::ground_frame{{index % 5 == 0 ? map::lattice_unit{3, 2} : map::lattice_unit{1, 1},
                                    {1, 100},
                                    index % 2 == 0 ? map::row_direction::positive_z : map::row_direction::negative_z}};
    const map::patch_key_view floor_key{"floor", x, z}, ceiling_key{"ceiling", x, z};
    auto floor = patch_of(floor_key, column, row, 30 + drift, legacy, false);
    if (fault == "floor-hole")
        *const_cast<std::uint64_t*>(floor->view.presence.data()) = 62;
    if (fault == "equal-floor")
        std::fill_n(const_cast<std::int32_t*>(floor->view.heights.data()), 12, 100);
    auto ceiling = patch_of(ceiling_key, column, row, 320 + drift, false, opening && fault != "present-opening");
    const auto floor_ref = [floor_key](std::string_view id) { return map::record_ref{id, floor_key}; };
    const auto ceiling_ref = [ceiling_key](std::string_view id) { return map::record_ref{id, ceiling_key}; };
    const auto cave = floor_ref("a-cave"), outside = floor_ref("c-outside"), room_ref = floor_ref("d-room"),
               alias = floor_ref("b-alias");
    surfaces_[0] = {{"ceiling", frame, 1, 0}, {}, {}};
    surfaces_[1] = {{"floor", frame, 0, static_cast<std::uint8_t>(legacy)}, {}, {}};
    if (index % 3 == 1 && !legacy)
        surfaces_[1].indoor = map::space_indoor_span{"span", cave, 3, 9, span_tags_};

    const auto lx = x * 64 + column, lz = z * 64 + row;
    const auto vertex = [&](int dx) { return map::lattice_vertex{"floor", {lx + dx, lz, 1}}; };
    interval_ = {vertex(0), vertex(1), vertex(2)};
    bottom_ = {map::chain_vertex{vertex(0), 25}, {vertex(1), 38}, {vertex(2), 25}};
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
             : legacy                 ? cave
                                      : alias,
             floor_key,
             footprint_slots_,
             {legacy ? map::bound_kind::legacy_exterior_v1 : map::bound_kind::support_floor, "floor", {}},
             legacy    ? map::bound_ref{map::bound_kind::open_top, {}, {}}
             : opening ? map::bound_ref{map::bound_kind::horizontal_opening, {}, ceiling_ref("opening")}
                       : map::bound_ref{map::bound_kind::ceiling, "ceiling", {}}}},
    };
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
        room_rect_[0] = {lx, lz, lx + 1, lz + 1};
        if (fault == "pair-capacity") {
            long_ring_.resize(4097, {lx, lz, 1});
            rings_[0] = long_ring_;
        }
        const std::span<const map::water_ring> rings = long_ring_.empty() ? std::span<const map::water_ring>{} : rings_;
        floor->records.push_back({"room-prism", map::prism_domain{room_ref,
                                                                  fault == "wrong-parent" ? outside : cave,
                                                                  "",
                                                                  fault == "missing-storey" ? "missing" : "storey",
                                                                  {frame.lattice, room_rect_, rings},
                                                                  fault == "prism-precision" ? 1e-25F : 1.0F,
                                                                  2}});
    }
    if (linked_floor)
        std::ranges::reverse(floor->records);

    patches_[0] = map::patch_storage::finish(std::move(ceiling));
    patches_[1] = map::patch_storage::finish(std::move(floor));
    reads_ = {map::space_patch_read{ceiling_key, map::surface_patch_status::present, &*patches_[0], {}},
              map::space_patch_read{floor_key, map::surface_patch_status::present, &*patches_[1], {}}};
    for (const auto& patch : patches_)
        for (const auto& record : patch->data().records)
            records_.push_back({{record.id, patch->data().key}, {}});
    std::ranges::sort(
        records_, [](const auto& a, const auto& b) { return map::compare_record_ref(a.reference, b.reference) < 0; });
    view.surfaces = surfaces_;
    view.reads = reads_;
    view.records = records_;
    view.witness.complete = true;
    view.has_effective_context = room || limits.has_value();
    if (limits)
        view.scope.limits = *limits;
    view.lists_every_surface = true;
    if (room || limits)
        view.building.storeys = storeys_;
    for (std::size_t i = 0; i < centres.size(); ++i)
        REQUIRE(map::frame_world(frame, {2 * (lx + static_cast<std::int64_t>(i)) + 1, 2 * lz + 1, 2}, centres[i]) ==
                map::exact_status::ok);
    for (std::size_t i = 0; i < portal_points.size(); ++i)
        REQUIRE(map::frame_world(frame, {2 * lx + static_cast<std::int64_t>(i), 2 * lz, 2}, portal_points[i]) ==
                map::exact_status::ok);
}

} // namespace map_space_tests
