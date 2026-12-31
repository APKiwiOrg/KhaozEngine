#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_query_io.hpp"
#include "tiles_query_view.hpp"

namespace {
using namespace khaoz::worlddata::tiles;
} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_raycast_ground(khaoz_worldstore_token lease,
                                                   const khaoz_tiles_read_context* context,
                                                   const khaoz_tiles_ray_request* request, khaoz_tiles_ray_hit* hit,
                                                   khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        return answer_query(scope, {lease, context, product_need::world}, request, hit, outcome, refusal,
                            raycast_ground);
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_query_ground_ray(const void* view, const khaoz_tiles_ray_request* request,
                                                     khaoz_tiles_ray_hit* hit, khaoz_tiles_product_outcome* outcome) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto* held = static_cast<const held_tile_queries*>(view);
        const std::array inputs{output_range(held), output_range(request)};
        if (!clear_product_records(inputs, {}, hit, outcome))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (const auto status = check_descriptor(request); status != KHAOZ_OK)
            return status;
        product_outcome failure;
        const auto answer = ground_hit(scope, held->read(), kernel_request(*request), failure);
        if (failure.failed())
            *outcome = outcome_record(failure);
        else
            *hit = result_record(answer);
        return KHAOZ_OK;
    });
}
