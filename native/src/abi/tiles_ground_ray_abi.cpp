#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_product_io.hpp"
#include "worlddata/tiles/ground_ray.hpp"

#include <array>
#include <memory>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

ray_request ray_of(const khaoz_tiles_ray_request& request) noexcept {
    const auto vector = [](const khaoz_tiles_vec3& value) { return vec3{value.x, value.y, value.z}; };
    return {request.plane, vector(request.origin), vector(request.direction), request.max_metres};
}

khaoz_tiles_ray_hit hit_record(const ray_hit& hit) noexcept {
    return {{hit.tile.x, hit.tile.z, hit.tile.plane},
            {hit.point.x, hit.point.y, hit.point.z},
            hit.distance_metres,
            static_cast<std::uint8_t>(hit.found ? 1 : 0),
            {}};
}
} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_raycast_ground(khaoz_worldstore_token lease,
                                                   const khaoz_tiles_read_context* context,
                                                   const khaoz_tiles_ray_request* request, khaoz_tiles_ray_hit* hit,
                                                   khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(context), output_range(request)};
        if (!clear_product_records(inputs, {}, hit, outcome, refusal))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (const auto status = check_descriptor(request); status != KHAOZ_OK)
            return status;
        const auto evaluate = [&](const std::shared_ptr<const version>& owner, product_outcome& failure) {
            return raycast_ground(scope, *owner, ray_of(*request), failure);
        };
        const auto deliver = [&](const ray_hit& found) -> khaoz_status {
            *hit = hit_record(found);
            return KHAOZ_OK;
        };
        return read_product({lease, context, product_need::world}, *outcome, *refusal, evaluate, deliver);
    });
}
