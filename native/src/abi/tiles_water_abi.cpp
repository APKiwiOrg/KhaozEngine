#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_water_io.hpp"
#include "worlddata/tiles/water_bodies.hpp"

#include <array>
#include <cstdint>
#include <memory>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_is_water(khaoz_worldstore_token lease, const khaoz_tiles_read_context* context,
                                             khaoz_tiles_tile_coord tile, std::uint8_t* water,
                                             khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(context)};
        if (!clear_product_records(inputs, {}, water, outcome, refusal))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto evaluate = [&](const std::shared_ptr<const version>& owner, product_outcome& failure) {
            return is_water(*owner, {tile.x, tile.z, tile.plane}, failure);
        };
        const auto deliver = [&](bool found) -> khaoz_status {
            *water = static_cast<std::uint8_t>(found ? 1 : 0);
            return KHAOZ_OK;
        };
        return read_product({lease, context, product_need::catalog}, *outcome, *refusal, evaluate, deliver);
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_read_water(khaoz_worldstore_token lease, const khaoz_tiles_read_context* context,
                                               khaoz_tiles_region_coord region, std::int32_t plane,
                                               const khaoz_tiles_water_buffers* buffers,
                                               khaoz_tiles_water_counts* counts, khaoz_tiles_product_outcome* outcome,
                                               khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(context), output_range(buffers)};
        if (!clear_product_records(inputs, water_destinations(buffers), counts, outcome, refusal))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto evaluate = [&](const std::shared_ptr<const version>& owner, product_outcome& failure) {
            return collect_water(scope, *owner, {region.rx, region.rz}, plane, failure);
        };
        const auto deliver = [&](const water_product& product) { return copy_water(product, true, *buffers, *counts); };
        return read_product({lease, context, product_need::catalog}, *outcome, *refusal, evaluate, deliver);
    });
}
