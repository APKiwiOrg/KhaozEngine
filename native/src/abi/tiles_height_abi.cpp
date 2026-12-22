#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_product_io.hpp"
#include "worlddata/tiles/ground_height.hpp"

#include <array>
#include <memory>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

struct height_call {
    khaoz_worldstore_token lease;
    const khaoz_tiles_read_context* context;
    const khaoz_tiles_height_request* request;
    khaoz_tiles_height_result* result;
    khaoz_tiles_product_outcome* outcome;
    khaoz_tiles_refusal* refusal;
};

template <class Sample>
khaoz_status answer_height(const khaoz::fp::FpScope& scope, const height_call& call, Sample sample) {
    const std::array inputs{output_range(call.context), output_range(call.request)};
    if (!clear_product_records(inputs, {}, call.result, call.outcome, call.refusal))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (const auto status = check_descriptor(call.request); status != KHAOZ_OK)
        return status;
    const auto evaluate = [&](const std::shared_ptr<const version>& owner, product_outcome& failure) {
        return sample(scope, *owner, {call.request->world_x, call.request->world_z, call.request->plane}, failure);
    };
    const auto deliver = [&](const height_result& height) -> khaoz_status {
        call.result->height_metres = height.metres;
        call.result->found = height.found ? 1 : 0;
        return KHAOZ_OK;
    };
    return read_product({call.lease, call.context, product_need::world}, *call.outcome, *call.refusal, evaluate,
                        deliver);
}
} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_sample_bilinear(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, const khaoz_tiles_height_request* request,
    khaoz_tiles_height_result* result, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        return answer_height(scope, {lease, context, request, result, outcome, refusal}, sample_bilinear);
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_sample_ground(khaoz_worldstore_token lease, const khaoz_tiles_read_context* context,
                                                  const khaoz_tiles_height_request* request,
                                                  khaoz_tiles_height_result* result,
                                                  khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        return answer_height(scope, {lease, context, request, result, outcome, refusal}, sample_ground);
    });
}
