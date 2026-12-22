#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_product_io.hpp"
#include "worlddata/tiles/ground_lattice.hpp"

#include <array>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

khaoz_tiles_region_coord key_record(region_coord key) noexcept { return {key.rx, key.rz}; }

khaoz_tiles_corner_sample sample_record(const corner_sample& sample) noexcept {
    khaoz_tiles_corner_sample record{};
    record.height_cm = sample.height_cm;
    record.source_cm = sample.source_cm;
    record.height_metres = sample.height_metres;
    record.owner = key_record(sample.owner);
    record.source_plane = sample.source_plane;
    record.has_owner = sample.has_owner ? 1 : 0;
    record.authored = sample.authored ? 1 : 0;
    return record;
}

khaoz_tiles_corner_result corner_record(const corner_result& corner) noexcept {
    khaoz_tiles_corner_result record{};
    record.legacy = sample_record(corner.legacy);
    record.strict = sample_record(corner.strict);
    std::ranges::transform(corner.inspected, record.inspected, key_record);
    record.blocking_owner = key_record(corner.blocking_owner);
    record.inspected_count = corner.inspected_count;
    record.availability = static_cast<std::uint8_t>(corner.availability);
    return record;
}
} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_read_corner(khaoz_worldstore_token lease, const khaoz_tiles_read_context* context,
                                                khaoz_tiles_tile_coord tile, uint8_t mode,
                                                khaoz_tiles_corner_result* result, khaoz_tiles_product_outcome* outcome,
                                                khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(context)};
        if (!clear_product_records(inputs, {}, result, outcome, refusal) || mode > KHAOZ_TILES_CORNER_STRICT)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto evaluate = [&](const std::shared_ptr<const version>& owner, product_outcome& failure) {
            return read_corner(scope, *owner, {tile.x, tile.z, tile.plane}, static_cast<corner_mode>(mode), failure);
        };
        const auto deliver = [&](const corner_result& corner) -> khaoz_status {
            *result = corner_record(corner);
            return KHAOZ_OK;
        };
        return read_product({lease, context, product_need::world}, *outcome, *refusal, evaluate, deliver);
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_sample_bilinear(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, const khaoz_tiles_height_request* request,
    khaoz_tiles_height_result* result, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(context), output_range(request)};
        if (!clear_product_records(inputs, {}, result, outcome, refusal))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (const auto status = check_descriptor(request); status != KHAOZ_OK)
            return status;
        const auto evaluate = [&](const std::shared_ptr<const version>& owner, product_outcome& failure) {
            return sample_bilinear(scope, *owner, {request->world_x, request->world_z, request->plane}, failure);
        };
        const auto deliver = [&](const height_result& height) -> khaoz_status {
            result->height_metres = height.metres;
            result->found = height.found ? 1 : 0;
            return KHAOZ_OK;
        };
        return read_product({lease, context, product_need::world}, *outcome, *refusal, evaluate, deliver);
    });
}
