#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_product_io.hpp"
#include "worlddata/tiles/physics_rows.hpp"

#include <algorithm>
#include <array>
#include <cstdint>
#include <iterator>
#include <memory>
#include <vector>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

struct row_source {
    region_coord region;
    std::int32_t plane;
    std::uint32_t object_slot, part_slot;
    std::int64_t object_id;
};

template <class Shape>
khaoz_tiles_authored_row row_record(khaoz_tiles_collider_kind kind, const row_source& source,
                                    const Shape& shape) noexcept {
    khaoz_tiles_authored_row record{};
    record.object_id = source.object_id;
    record.region = {source.region.rx, source.region.rz};
    record.plane = source.plane;
    record.object_slot = source.object_slot;
    record.part_slot = source.part_slot;
    record.centre = {shape.centre.x, shape.centre.y, shape.centre.z};
    record.half_extents = {shape.half_extents.x, shape.half_extents.y, shape.half_extents.z};
    const std::array turn{shape.orientation.x, shape.orientation.y, shape.orientation.z, shape.orientation.w};
    std::ranges::copy(turn, std::begin(record.orientation));
    record.kind = static_cast<std::uint8_t>(kind);
    return record;
}

khaoz_tiles_authored_row box_record(const sourced_box& box) noexcept {
    const auto& [region, plane, object_slot, box_slot, object_id] = box.source;
    return row_record(KHAOZ_TILES_COLLIDER_OBJECT, {region, plane, object_slot, box_slot, object_id}, box.placed);
}

khaoz_tiles_authored_row deck_record(const sourced_deck& deck) noexcept {
    const auto& [region, plane, object_slot, surface_slot] = deck.source;
    return row_record(KHAOZ_TILES_COLLIDER_WALK_SURFACE, {region, plane, object_slot, surface_slot, deck.object_id},
                      deck);
}
} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_read_physics_rows(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, khaoz_tiles_region_coord region,
    std::int32_t plane, float thickness, const khaoz_tiles_authored_buffers* buffers,
    khaoz_tiles_authored_counts* counts, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(context), output_range(buffers)};
        std::array<output_range, 2> destinations;
        if (inputs.back().valid)
            destinations = {output_range(buffers->boxes, buffers->box_capacity),
                            output_range(buffers->decks, buffers->deck_capacity)};
        if (!clear_product_records(inputs, destinations, counts, outcome, refusal))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto evaluate = [&](const std::shared_ptr<const version>& owner, product_outcome& failure) {
            return physics_rows(scope, *owner, {region.rx, region.rz}, plane, thickness, failure);
        };
        const auto deliver = [&](const authored_rows& found) {
            std::vector<khaoz_tiles_authored_row> boxes(found.boxes.size()), decks(found.decks.size());
            std::ranges::transform(found.boxes, boxes.begin(), box_record);
            std::ranges::transform(found.decks, decks.begin(), deck_record);
            return copy_product(
                {{boxes, buffers->boxes, buffers->box_capacity, {counts->boxes_written, counts->boxes_required}},
                 {decks, buffers->decks, buffers->deck_capacity, {counts->decks_written, counts->decks_required}}});
        };
        return read_product({lease, context, product_need::catalog}, *outcome, *refusal, evaluate, deliver);
    });
}
