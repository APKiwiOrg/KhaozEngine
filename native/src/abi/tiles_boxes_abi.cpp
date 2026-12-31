#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_product_io.hpp"
#include "tiles_query_view.hpp"
#include "worlddata/tiles/collision_boxes.hpp"

#include <algorithm>
#include <array>
#include <cstdint>
#include <iterator>
#include <memory>
#include <optional>
#include <vector>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

/// Whether the fields that belong to the other mode are zero.
bool other_mode_is_clear(const khaoz_tiles_box_request& request) noexcept {
    if (request.mode == KHAOZ_TILES_PLACEMENT_SUPPLIED)
        return request.region.rx == 0 && request.region.rz == 0 && request.object_slot == 0 && request.box_slot == 0;
    const auto& tile = request.anchor_tile;
    const auto& box = request.box;
    const std::array degrees_and_metres{
        request.yaw_offset_degrees, box.min_x, box.max_x, box.min_y, box.max_y, box.min_z, box.max_z, box.yaw_degrees};
    return tile.x == 0 && tile.z == 0 && tile.plane == 0 && request.size_x == 0 && request.size_z == 0 &&
           request.rotation == 0 && std::ranges::all_of(degrees_and_metres, [](float value) { return value == 0.0F; });
}

khaoz_status check_request(const khaoz_tiles_box_request* request) noexcept {
    if (const auto status = check_descriptor(request); status != KHAOZ_OK)
        return status;
    const bool reserved_clear = std::ranges::all_of(request->reserved, [](std::uint8_t byte) { return byte == 0; });
    return request->mode <= KHAOZ_TILES_PLACEMENT_ATTACHED && reserved_clear && other_mode_is_clear(*request)
               ? KHAOZ_OK
               : KHAOZ_ERROR_INVALID_ARGUMENT;
}

khaoz_tiles_placed_box box_record(const sourced_box& row) noexcept {
    const auto& [source, placed] = row;
    khaoz_tiles_placed_box record{};
    record.object_id = source.object_id;
    record.region = {source.region.rx, source.region.rz};
    record.plane = source.plane;
    record.object_slot = source.object_slot;
    record.box_slot = source.box_slot;
    record.centre = {placed.centre.x, placed.centre.y, placed.centre.z};
    record.half_extents = {placed.half_extents.x, placed.half_extents.y, placed.half_extents.z};
    record.bottom = placed.bottom;
    record.top = placed.top;
    record.yaw_degrees = placed.yaw_degrees;
    const std::array turn{placed.orientation.x, placed.orientation.y, placed.orientation.z, placed.orientation.w};
    std::ranges::copy(turn, std::begin(record.orientation));
    record.found = 1;
    return record;
}

std::optional<placed_box> supplied_box(const khaoz::fp::FpScope& scope, const product_view& view,
                                       const loaded_corners& loaded, const khaoz_tiles_box_request& request,
                                       product_outcome& outcome) {
    catalog_archetype archetype;
    archetype.size_x = request.size_x;
    archetype.size_z = request.size_z;
    archetype.yaw_offset_degrees = request.yaw_offset_degrees;
    object_ref object;
    object.x = request.anchor_tile.x;
    object.z = request.anchor_tile.z;
    object.plane = request.anchor_tile.plane;
    object.rotation = request.rotation;
    const auto& given = request.box;
    const catalog_box box{given.min_x, given.max_x, given.min_y,      given.max_y,
                          given.min_z, given.max_z, given.yaw_degrees};
    return place_box(scope, view, loaded, {archetype, object}, box, outcome);
}

struct box_call {
    const khaoz::fp::FpScope& scope;
    const khaoz_tiles_box_request& request;
    const version& snapshot;

    [[nodiscard]] std::optional<sourced_box> supplied(product_outcome& outcome) const {
        const auto view = product_view_of(snapshot, product_need::world);
        return with_source({}, supplied_box(scope, view, loaded_corners(view), request, outcome));
    }

    [[nodiscard]] std::optional<sourced_box> attached(product_outcome& outcome) const {
        const region_coord region{request.region.rx, request.region.rz};
        const auto [owner, box] = find_box(product_view_of(snapshot, product_need::catalog), region,
                                           request.object_slot, request.box_slot, outcome);
        if (!box)
            return std::nullopt;
        const auto object = borrowed(owner.object);
        return with_source({region, object.plane, request.object_slot, request.box_slot, object.id},
                           place_box(scope, snapshot, {*owner.archetype, object}, *box, outcome));
    }

  private:
    static std::optional<sourced_box> with_source(const box_source& source, const std::optional<placed_box>& placed) {
        return placed ? std::optional(sourced_box{source, *placed}) : std::nullopt;
    }
};
} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_place_box(khaoz_worldstore_token lease, const khaoz_tiles_read_context* context,
                                              const khaoz_tiles_box_request* request, khaoz_tiles_placed_box* box,
                                              khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(context), output_range(request)};
        if (!clear_product_records(inputs, {}, box, outcome, refusal))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (const auto status = check_request(request); status != KHAOZ_OK)
            return status;
        const bool attached = request->mode == KHAOZ_TILES_PLACEMENT_ATTACHED;
        const auto evaluate = [&](const std::shared_ptr<const version>& owner, product_outcome& failure) {
            const box_call call{scope, *request, *owner};
            return attached ? call.attached(failure) : call.supplied(failure);
        };
        const auto deliver = [&](const std::optional<sourced_box>& found) -> khaoz_status {
            if (found)
                *box = box_record(*found);
            return KHAOZ_OK;
        };
        return read_product({lease, context, attached ? product_need::catalog : product_need::world}, *outcome,
                            *refusal, evaluate, deliver);
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_query_supplied_box(const void* view, const khaoz_tiles_box_request* request,
                                                       const khaoz_tiles_corner_range* loaded,
                                                       khaoz_tiles_placed_box* box,
                                                       khaoz_tiles_product_outcome* outcome) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto* held = static_cast<const held_tile_queries*>(view);
        if (!clear_product_records(std::array{output_range(held), output_range(request), output_range(loaded)}, {}, box,
                                   outcome))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (const auto status = check_request(request); status != KHAOZ_OK)
            return status;
        if (const auto status = check_descriptor(loaded); status != KHAOZ_OK)
            return status;
        if (request->mode != KHAOZ_TILES_PLACEMENT_SUPPLIED || loaded->x0 > loaded->x1 || loaded->z0 > loaded->z1)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const loaded_corners bounds({0, loaded->x0, loaded->x1, loaded->z0, loaded->z1}, held->geometry().tile_size);
        product_outcome failure;
        const auto answer = supplied_box(scope, held->read(), bounds, *request, failure);
        if (failure.failed())
            *outcome = outcome_record(failure);
        else if (answer)
            *box = box_record({{}, *answer});
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_read_placed_boxes(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, khaoz_tiles_region_coord region,
    std::int32_t plane, const khaoz_tiles_box_buffers* buffers, khaoz_tiles_box_counts* counts,
    khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(context), output_range(buffers)};
        std::array<output_range, 1> destinations;
        if (inputs.back().valid)
            destinations = {output_range(buffers->boxes, buffers->box_capacity)};
        if (!clear_product_records(inputs, destinations, counts, outcome, refusal) || buffers->reserved != 0)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto measure = [&](const std::shared_ptr<const version>& owner, product_outcome& failure) {
            std::uint64_t count = 0;
            count_placed_boxes(scope, *owner, {region.rx, region.rz}, plane, count, failure);
            return count;
        };
        const auto fit = [&](std::uint64_t count) {
            return size_product(
                {product_size{count, buffers->box_capacity, {counts->boxes_written, counts->boxes_required}}});
        };
        const auto build = [&](const std::shared_ptr<const version>& owner, product_outcome& failure) {
            return read_placed_boxes(scope, *owner, {region.rx, region.rz}, plane, failure);
        };
        const auto deliver = [&](const std::vector<sourced_box>& found) {
            std::vector<khaoz_tiles_placed_box> rows(found.size());
            std::ranges::transform(found, rows.begin(), box_record);
            return copy_product(
                {{rows, buffers->boxes, buffers->box_capacity, {counts->boxes_written, counts->boxes_required}}});
        };
        return read_measured_product({lease, context, product_need::catalog}, *outcome, *refusal, measure, fit, build,
                                     deliver);
    });
}
