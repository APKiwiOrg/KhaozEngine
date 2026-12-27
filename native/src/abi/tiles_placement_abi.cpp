#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_product_io.hpp"
#include "worlddata/tiles/placement.hpp"

#include <algorithm>
#include <array>
#include <memory>
#include <span>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

/// Whether the fields that belong to the other mode are zero.
bool other_mode_is_clear(const khaoz_tiles_placement_desc& desc) noexcept {
    if (desc.mode == KHAOZ_TILES_PLACEMENT_SUPPLIED)
        return desc.region.rx == 0 && desc.region.rz == 0 && desc.object_slot == 0;
    const auto& tile = desc.anchor_tile;
    return tile.x == 0 && tile.z == 0 && tile.plane == 0 && desc.size_x == 0 && desc.size_z == 0 &&
           desc.rotation == 0 && desc.yaw_offset_degrees == 0.0F;
}

khaoz_status check_request(const khaoz_tiles_placement_desc* desc) noexcept {
    if (const auto status = check_descriptor(desc); status != KHAOZ_OK)
        return status;
    const bool reserved_clear = std::ranges::all_of(desc->reserved, [](std::uint8_t byte) { return byte == 0; });
    return desc->mode <= KHAOZ_TILES_PLACEMENT_ATTACHED && reserved_clear && other_mode_is_clear(*desc)
               ? KHAOZ_OK
               : KHAOZ_ERROR_INVALID_ARGUMENT;
}

void add_object(khaoz_tiles_placement_row& row, const object_ref& object) noexcept {
    row.object_id = object.id;
    row.anchor_tile = {object.x, object.z, object.plane};
    row.rotation = object.rotation;
}

void add_pose(khaoz_tiles_placement_row& row, const placement_pose& pose) noexcept {
    row.rotated_size_x = pose.rotated_size.x;
    row.rotated_size_z = pose.rotated_size.z;
    row.yaw_radians = pose.yaw_radians;
    row.cos_yaw = pose.turn.cos;
    row.sin_yaw = pose.turn.sin;
    row.anchor = {pose.anchor.x, pose.anchor.y, pose.anchor.z};
    row.anchor_local_x = pose.local_anchor.x;
    row.anchor_local_z = pose.local_anchor.z;
    auto matrix = std::span<float>(row.local_to_world);
    for (const auto& values : pose.local_to_world.rows) {
        std::ranges::copy(values, matrix.begin());
        matrix = matrix.subspan(values.size());
    }
    const std::array turn{pose.orientation.x, pose.orientation.y, pose.orientation.z, pose.orientation.w};
    std::ranges::copy(turn, std::begin(row.orientation));
    row.resolved = 1;
}

struct placement_call {
    const khaoz::fp::FpScope& scope;
    const khaoz_tiles_placement_desc& desc;
    const version& snapshot;

    [[nodiscard]] placement_pose pose(const placement& placed, product_outcome& outcome) const {
        const auto tile_size = product_view_of(snapshot, product_need::world).geometry.tile_size;
        return place(scope, snapshot, placed, {desc.origin_x, desc.origin_z, tile_size}, outcome);
    }

    [[nodiscard]] khaoz_tiles_placement_row supplied(product_outcome& outcome) const {
        catalog_archetype archetype;
        archetype.size_x = desc.size_x;
        archetype.size_z = desc.size_z;
        archetype.yaw_offset_degrees = desc.yaw_offset_degrees;
        object_ref object;
        object.x = desc.anchor_tile.x;
        object.z = desc.anchor_tile.z;
        object.plane = desc.anchor_tile.plane;
        object.rotation = desc.rotation;
        khaoz_tiles_placement_row row{};
        add_object(row, object);
        add_pose(row, pose({archetype, object}, outcome));
        return row;
    }

    [[nodiscard]] khaoz_tiles_placement_row attached(product_outcome& outcome) const {
        khaoz_tiles_placement_row row{};
        row.region = desc.region;
        row.object_slot = desc.object_slot;
        const auto view = product_view_of(snapshot, product_need::catalog);
        const auto [held, archetype] =
            find_attached(view, {desc.region.rx, desc.region.rz}, desc.object_slot, outcome);
        if (!held)
            return row;
        row.has_object = 1;
        const auto object = borrowed(held);
        add_object(row, object);
        if (archetype) {
            row.roof = archetype->is_roof ? 1 : 0;
            add_pose(row, pose({*archetype, object}, outcome));
        }
        return row;
    }
};
} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_yaw_radians(const khaoz_tiles_yaw_desc* desc, float* radians,
                                                khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(desc)};
        if (!clear_product_records(inputs, {}, radians, refusal))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (const auto status = check_descriptor(desc); status != KHAOZ_OK)
            return status;
        *radians = yaw_radians(scope, desc->rotation, desc->yaw_offset_degrees);
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_place_object(khaoz_worldstore_token lease, const khaoz_tiles_read_context* context,
                                                 const khaoz_tiles_placement_desc* desc, khaoz_tiles_placement_row* row,
                                                 khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(context), output_range(desc)};
        if (!clear_product_records(inputs, {}, row, outcome, refusal))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (const auto status = check_request(desc); status != KHAOZ_OK)
            return status;
        const bool attached = desc->mode == KHAOZ_TILES_PLACEMENT_ATTACHED;
        const auto evaluate = [&](const std::shared_ptr<const version>& owner, product_outcome& failure) {
            const placement_call call{scope, *desc, *owner};
            return attached ? call.attached(failure) : call.supplied(failure);
        };
        const auto deliver = [&](const khaoz_tiles_placement_row& found) -> khaoz_status {
            *row = found;
            return KHAOZ_OK;
        };
        return read_product({lease, context, attached ? product_need::catalog : product_need::world}, *outcome,
                            *refusal, evaluate, deliver);
    });
}
