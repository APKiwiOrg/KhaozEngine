#include "map_window_oracle_far_ring.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <cstdint>
#include <iomanip>
#include <utility>

namespace map_window_oracle {
namespace {

constexpr std::array<std::int32_t, 4> cells{0, 1, 64, 65};
constexpr space_record exterior{space_kind::exterior, {}, {}, {}, {}, {}, {}};

struct ring_store {
    std::int32_t numerator;
    std::int32_t denominator;
    std::int64_t slot;
};

struct ring_place {
    std::int64_t x;
    std::int64_t outer_slot;
};

/// A ring over the cells from x on, whose records lie on a patch of the floor far.
void store_ring(map_rows& map, const ring_store& store, const ring_place& place) {
    const auto x = place.x;
    const patch_key_view far_key{"far", store.slot, 0};
    const patch_key_view near_key{"floor", 0, 0};
    floor_rows floor(map, {"floor", 1, 1, 15});
    floor_rows far(map, {"far", store.numerator, store.denominator, 50});
    floor_rows other(map, {"ring-floor", 1, 1, 100, surface_role::support_floor, row_direction::negative_z});
    const patch_key_view other_key{"ring-floor", place.outer_slot, 0};
    const record_ref parent{"ring-yard", far_key};
    const record_ref outer{"ring-outer", other_key};
    const std::array<water_rect, 1> area{{{x, 0, x + 3, 2}}};
    const std::array<topology_record, 4> far_records{{
        {"outdoor", exterior},
        {"ring-yard", space_record{space_kind::exterior, outer, {}, {}, {}, {}, {}}},
        {"room", space_record{space_kind::room, parent, {}, {}, {}, {}, {}}},
        {"ring",
         prism_domain{
             {"room", far_key}, parent, "", "storey", {{{1, 1}, {1, 100}, row_direction::negative_z}, area, {}}, 1, 4}},
    }};
    const std::array near_records{
        topology_record{"footprint", space_footprint{{"outdoor", far_key},
                                                     near_key,
                                                     cells,
                                                     {bound_kind::support_floor, near_key.surface_id, {}},
                                                     {bound_kind::open_top, {}, {}}}}};
    const std::array<topology_record, 1> other_records{{{"ring-outer", exterior}}};
    floor.patch(near_key, near_records);
    far.patch(far_key, far_records);
    other.patch(other_key, other_records);
    const patch_key_view grounded{"ring-floor", 0, 0};
    const std::array grounded_cell{static_cast<std::int32_t>(x)};
    const std::array grounded_records{
        topology_record{"ring-floor-cell", space_footprint{parent,
                                                           grounded,
                                                           grounded_cell,
                                                           {bound_kind::support_floor, grounded.surface_id, {}},
                                                           {bound_kind::open_top, {}, {}}}}};
    other.patch(grounded, grounded_records, static_cast<std::int32_t>(x), 0, 1);
    floor.finish();
    far.finish();
    other.finish();
    map.borders.push_back({static_cast<float>(x), 0, 1});
}

void add_patch_borders(map_rows& map, const ring_store& store) {
    for (const auto slot : {store.slot, store.slot + 1})
        map.borders.push_back(
            {static_cast<float>(static_cast<double>(slot * slot_cells_per_side * store.numerator) / store.denominator),
             0, 1});
}

void five_nanometre_ring(map_rows& map, std::uint32_t seed) {
    constexpr std::int32_t cells_per_metre = 200000000;
    const std::int64_t place = 40 + seed % 39;
    const ring_store store{1, cells_per_metre, cells_per_metre / 8 * place};
    store_ring(map, store, {.x = 4 + seed % 8, .outer_slot = place + 1});
    add_patch_borders(map, store);
}

/// The far patch starts or ends beside a multiple of 128 m, where a local coordinate is tiny.
void real_size_ring(map_rows& map, std::uint32_t sample) {
    struct cell_size {
        std::int32_t numerator;
        std::int32_t denominator;
        std::int64_t slots_in_128_metres;
    };
    constexpr std::array<cell_size, 4> sizes{
        {{33333333, 100000000, 6}, {50000001, 100000000, 4}, {3333333, 10000000, 6}, {10000001, 10000000, 2}}};
    const auto& size = sizes[sample % sizes.size()];
    constexpr auto count = static_cast<std::uint32_t>(sizes.size());
    const std::int64_t ends_there = sample / count % 2;
    const std::int64_t frame = 1 + sample / (2 * count);
    const ring_store store{size.numerator, size.denominator, size.slots_in_128_metres * frame - ends_there};
    store_ring(map, store, {.x = 4 + sample % 8, .outer_slot = 41 + sample % 39});
    add_patch_borders(map, store);
}

} // namespace

void far_ring(map_rows& map, std::uint32_t seed) {
    constexpr std::array<std::int64_t, 4> cells_per_metre{8, 40, 200, 1000};
    const std::int64_t place = 40 + seed % 39;
    const auto fine = cells_per_metre[seed / static_cast<std::uint32_t>(map_kind::count) % cells_per_metre.size()];
    store_ring(map,
               seed % 16 == 6 ? ring_store{1, 1, place}
                              : ring_store{1, static_cast<std::int32_t>(fine), fine * place / 8},
               {.x = 4 + seed % 8, .outer_slot = place + 1});
}

long_fraction_map make_long_fraction_map(std::uint32_t row) {
    constexpr std::uint32_t five_nanometre_rings = 11;
    constexpr std::uint32_t rings = five_nanometre_rings + 8;
    REQUIRE(row < long_fraction_rows);
    if (row >= rings)
        return {make_five_nanometre_grid(row - rings),
                (4 * (row - rings) + 3) * static_cast<std::uint32_t>(map_kind::count)};
    map_rows map;
    map.poses << std::setprecision(17);
    if (row < five_nanometre_rings)
        five_nanometre_ring(map, (row + 1) * static_cast<std::uint32_t>(map_kind::count) +
                                     static_cast<std::uint32_t>(map_kind::far_ring));
    else
        real_size_ring(map, row - five_nanometre_rings);
    return {{encode_map(map, true), std::move(map.borders), map_kind::far_ring, ""}, row};
}

} // namespace map_window_oracle
