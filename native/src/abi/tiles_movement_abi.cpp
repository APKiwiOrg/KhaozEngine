#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_map_io.hpp"
#include "tiles_product_io.hpp"
#include "worlddata/tiles/movement.hpp"

#include <array>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

struct movement_records {
    std::uint8_t* result;
    khaoz_tiles_product_outcome* outcome;
    khaoz_tiles_refusal* refusal;
};

template <class Evaluate>
khaoz_status read_movement(khaoz_worldstore_token lease, const khaoz_tiles_read_context* context,
                           const movement_records& records, Evaluate evaluate) {
    const std::array inputs{output_range(context)};
    if (!clear_product_records(inputs, {}, records.result, records.outcome, records.refusal))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    std::shared_ptr<const version> owner;
    if (const auto status = acquire_map(lease, context, owner, *records.refusal); status != KHAOZ_OK || !owner)
        return status;
    const auto deliver = [&](bool allowed) -> khaoz_status {
        *records.result = allowed ? 1 : 0;
        return KHAOZ_OK;
    };
    return deliver_product(owner, *records.outcome, evaluate, deliver);
}
} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_can_stand(khaoz_worldstore_token lease, const khaoz_tiles_read_context* context,
                                              khaoz_tiles_tile_coord tile, int32_t size, uint8_t* result,
                                              khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto evaluate = [&](const std::shared_ptr<const version>& owner, product_outcome& failure) {
            return check_size(size, failure) && can_stand(map_view(*owner), {tile.x, tile.z, tile.plane}, size);
        };
        return read_movement(lease, context, {result, outcome, refusal}, evaluate);
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_can_step(khaoz_worldstore_token lease, const khaoz_tiles_read_context* context,
                                             khaoz_tiles_tile_coord tile, uint8_t direction, int32_t size,
                                             uint8_t* result, khaoz_tiles_product_outcome* outcome,
                                             khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto evaluate = [&](const std::shared_ptr<const version>& owner, product_outcome& failure) {
            return check_step(direction, size, failure) &&
                   can_step(map_view(*owner), {tile.x, tile.z, tile.plane}, direction, size);
        };
        return read_movement(lease, context, {result, outcome, refusal}, evaluate);
    });
}
