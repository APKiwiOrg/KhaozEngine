#include "map_window_oracle_maps.hpp"

#include "map_prefab_inventory_trace.hpp"
#include "map_window_oracle_map_rows.hpp"
#include "map_window_oracle_mix.hpp"

#include "common/fp_scope.hpp"

#include <array>
#include <cmath>
#include <cstdint>
#include <iomanip>
#include <numbers>
#include <utility>
#include <vector>

namespace map_window_oracle {
namespace {

constexpr std::array<std::int32_t, 4> cells{0, 1, 64, 65};

topology_record landing(std::string_view id, patch_key_view key, record_ref space) {
    return {id,
            space_footprint{
                space, key, cells, {bound_kind::support_floor, key.surface_id, {}}, {bound_kind::open_top, {}, {}}}};
}

std::array<chain_vertex, 2> line_on(patch_key_view patch, std::int64_t row, std::int32_t height) {
    const auto x = patch.slot_x * slot_cells_per_side;
    return {{{{patch.surface_id, {x, row, 1}}, height}, {{patch.surface_id, {x + 2, row, 1}}, height}}};
}

void extra_patches(floor_rows& floor, patch_key_view base, std::uint32_t sample) {
    const auto count = sample % 3;
    for (std::uint32_t i = 0; i < count; ++i)
        floor.patch({base.surface_id, base.slot_x, base.slot_z + 2 + i}, {}, 12, 7);
}

} // namespace

generated_map make_crossed_floors(std::uint32_t sample, bool place_buildings) {
    const khaoz::fp::FpScope fp;
    map_rows map;
    map.poses << std::setprecision(17);
    const auto west = 512 + 64 * static_cast<std::int64_t>(sample % 3);
    const patch_key_view near_key{"cross-near", west / 64, 0};
    const patch_key_view yard_first{"cross-yard", 20, 0};
    const patch_key_view yard_second{"cross-yard", 21, 0};
    const patch_key_view house_key{"cross-house", 40, 0};
    const patch_key_view far_key{"cross-far", 60, 0};
    constexpr auto rows = row_direction::negative_z;
    floor_rows near(map, {near_key.surface_id, 1, 1, 0, surface_role::support_floor, rows});
    floor_rows yard(map, {yard_first.surface_id, 1, 1, 0, surface_role::support_floor, rows});
    floor_rows house(map, {house_key.surface_id, 1, 1, 50, surface_role::support_floor, rows});
    floor_rows far(map, {far_key.surface_id, 1, 1, 100, surface_role::support_floor, rows});
    const record_ref outside{"cross-outside", yard_first};
    const record_ref inside{"cross-inside", yard_first};
    const record_ref lower{"cross-low", house_key};
    const record_ref upper{"cross-high", house_key};
    const bool stairs_variant = sample % 2 == 0;
    const std::array links{record_ref{"cross-stair", stairs_variant ? yard_second : house_key}};
    const std::array lower_geometry{lower};
    const std::array near_records{landing("cross-near-cells", near_key, outside)};
    const std::array yard_spaces{
        topology_record{outside.id, space_record{space_kind::exterior, {}, {}, {}, {}, {}, links}},
        topology_record{inside.id, space_record{space_kind::exterior, {}, {}, {}, {}, {}, links}},
    };
    const std::array yard_records{
        stairs_variant ? topology_record{links.front().id, vertical_link{outside, inside, {}, {}, lower_geometry}}
                       : topology_record{"cross-wall", wall_strip{lower, upper, strip_facing::two_sided, 1}},
    };
    const auto low_line = line_on(house_key, 2, 100);
    const auto high_line = line_on(house_key, 2, 300);
    std::vector<topology_record> house_records{
        landing("cross-house-cells", house_key, outside),
        {lower.id, boundary_chain{chain_kind::authored, {}, low_line}},
        {upper.id, boundary_chain{chain_kind::authored, {}, high_line}},
    };
    house_records.push_back(
        stairs_variant ? topology_record{"cross-control-wall", wall_strip{lower, upper, strip_facing::two_sided, 1}}
                       : topology_record{links.front().id, vertical_link{outside, inside, {}, {}, lower_geometry}});
    near.patch(near_key, near_records, 0, 0, 4);
    near.patch({near_key.surface_id, near_key.slot_x - 1, 0});
    yard.patch(yard_first, yard_spaces, 40, 0, 6);
    yard.patch(yard_second, yard_records, 24, 0, 6);
    house.patch(house_key, house_records, 0, 0, 6);
    house.patch({house_key.surface_id, house_key.slot_x + 1, 0});
    far.patch(far_key);
    far.patch({far_key.surface_id, far_key.slot_x + 1, 0});
    extra_patches(yard, yard_first, sample);
    extra_patches(house, house_key, sample);
    extra_patches(far, far_key, sample);
    near.finish();
    yard.finish();
    house.finish();
    far.finish();

    const double house_world = static_cast<double>(west + 30);
    const double yaw = sample % 2 == 0 ? 0 : std::numbers::pi / 8;
    const double scale = sample % 4 < 2 ? 1 : .5;
    const double house_origin = static_cast<double>(house_key.slot_x * slot_cells_per_side) * scale;
    surface_pose(map, yard_first.surface_id, static_cast<double>(west - yard_second.slot_x * slot_cells_per_side), 0, 0,
                 1);
    surface_pose(map, house_key.surface_id, house_world - std::cos(yaw) * house_origin, std::sin(yaw) * house_origin,
                 yaw, scale);
    surface_pose(map, far_key.surface_id, static_cast<double>(west + 192 - far_key.slot_x * slot_cells_per_side), 0, 0,
                 1);
    map.borders.push_back({static_cast<float>(west), -1, 1});
    for (const double row : {2, 3})
        map.borders.push_back({static_cast<float>(house_world - std::sin(yaw) * row * scale),
                               static_cast<float>(-std::cos(yaw) * row * scale), static_cast<float>(scale)});

    auto document = encode_map(map, false);
    if (sample % 3 == 2) {
        append_window_fixture(
            document, map_prefab_inventory_trace::file("fixtures/map/window-oracle/solid/seed-unread-moved-wall.json"),
            "cross-unread");
        map.borders.push_back({517, 4, 1});
    }
    if (!place_buildings || sample % 4 != 3)
        return {std::move(document), std::move(map.borders), map_kind::crossed_floors, ""};
    const auto variant =
        sample * static_cast<std::uint32_t>(map_kind::count) + static_cast<std::uint32_t>(map_kind::buildings);
    auto building = make_map(variant, map_use::with_others);
    append_window_fixture(document, std::move(building.document), "cross-building");
    map.borders.insert(map.borders.end(), building.borders.begin(), building.borders.end());
    return {std::move(document), std::move(map.borders), map_kind::crossed_floors, "mixed"};
}

} // namespace map_window_oracle
