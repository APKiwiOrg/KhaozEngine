#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_query_io.hpp"
#include "worlddata/tiles/ground_height.hpp"

namespace {
using namespace khaoz::worlddata::tiles;
} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_sample_bilinear(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, const khaoz_tiles_height_request* request,
    khaoz_tiles_height_result* result, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        return answer_query(scope, {lease, context, product_need::world}, request, result, outcome, refusal,
                            sample_bilinear);
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_sample_ground(khaoz_worldstore_token lease, const khaoz_tiles_read_context* context,
                                                  const khaoz_tiles_height_request* request,
                                                  khaoz_tiles_height_result* result,
                                                  khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        return answer_query(scope, {lease, context, product_need::world}, request, result, outcome, refusal,
                            sample_ground);
    });
}
