#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_product_io.hpp"
#include "tiles_query_view.hpp"
#include "worlddata/tiles/lowest_corner.hpp"

#include <array>
#include <cstdint>
#include <memory>

khaoz_status KHAOZ_CALL khaoz_tiles_lowest_corner(khaoz_worldstore_token lease, const khaoz_tiles_read_context* context,
                                                  const khaoz_tiles_corner_range* range, std::int16_t* lowest,
                                                  std::int64_t* corners_read, khaoz_tiles_product_outcome* outcome,
                                                  khaoz_tiles_refusal* refusal) {
    using namespace khaoz::worlddata;
    using namespace khaoz::worlddata::tiles;
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(context), output_range(range)};
        if (!clear_product_records(inputs, {}, lowest, corners_read, outcome, refusal))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (const auto status = check_descriptor(range); status != KHAOZ_OK)
            return status;
        const auto evaluate = [&](const std::shared_ptr<const version>& owner, product_outcome& failure) {
            return lowest_corner(scope, *owner, {range->plane, range->x0, range->x1, range->z0, range->z1}, failure);
        };
        const auto deliver = [&](const corner_minimum& found) -> khaoz_status {
            *lowest = found.height_cm;
            *corners_read = found.corners_read;
            return KHAOZ_OK;
        };
        return read_product({lease, context, product_need::world}, *outcome, *refusal, evaluate, deliver);
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_query_lowest_corner(const void* view, const khaoz_tiles_corner_range* range,
                                                        std::int16_t* height, std::int64_t* corners_read,
                                                        khaoz_tiles_product_outcome* outcome) {
    using namespace khaoz::worlddata::tiles;
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto* held = static_cast<const held_tile_queries*>(view);
        const std::array inputs{output_range(held), output_range(range)};
        if (!clear_product_records(inputs, {}, height, corners_read, outcome))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (const auto status = check_descriptor(range); status != KHAOZ_OK)
            return status;
        product_outcome failure;
        const auto found =
            lowest_corner(scope, held->read(), {range->plane, range->x0, range->x1, range->z0, range->z1}, failure);
        if (failure.failed()) {
            *outcome = outcome_record(failure);
        } else {
            *height = found.height_cm;
            *corners_read = found.corners_read;
        }
        return KHAOZ_OK;
    });
}
