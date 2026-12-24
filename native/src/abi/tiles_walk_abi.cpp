#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_query_io.hpp"
#include "worlddata/tiles/walk_queries.hpp"

namespace {
using namespace khaoz::worlddata::tiles;
} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_sample_walk_surface(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, const khaoz_tiles_height_request* request,
    khaoz_tiles_height_result* result, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        return answer_query(scope, {lease, context, product_need::catalog}, request, result, outcome, refusal,
                            sample_walk_surface);
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_raycast_walk_surface(khaoz_worldstore_token lease,
                                                         const khaoz_tiles_read_context* context,
                                                         const khaoz_tiles_ray_request* request,
                                                         khaoz_tiles_ray_hit* hit, khaoz_tiles_product_outcome* outcome,
                                                         khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        return answer_query(scope, {lease, context, product_need::catalog}, request, hit, outcome, refusal,
                            raycast_walk_surface);
    });
}
