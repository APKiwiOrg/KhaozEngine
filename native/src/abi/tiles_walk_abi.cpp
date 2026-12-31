#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_query_io.hpp"
#include "tiles_query_view.hpp"
#include "worlddata/tiles/walk_queries.hpp"

#include <algorithm>
#include <array>
#include <span>
#include <utility>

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

khaoz_status KHAOZ_CALL khaoz_tiles_query_walk_ray(const void* view, const khaoz_tiles_ray_request* request,
                                                   khaoz_tiles_ray_hit* hit, khaoz_tiles_product_outcome* outcome) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto* held = static_cast<const held_tile_queries*>(view);
        const std::array inputs{output_range(held), output_range(request)};
        if (!clear_product_records(inputs, {}, hit, outcome) || !held->has_catalog())
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (const auto status = check_descriptor(request); status != KHAOZ_OK)
            return status;
        product_outcome failure;
        const auto answer =
            walk_ray_first(scope, held->read(), held->surface_reach(), kernel_request(*request), failure);
        if (failure.failed())
            *outcome = outcome_record(failure);
        else
            *hit = result_record(answer);
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_query_walk_hits(const void* view, const khaoz_tiles_ray_request* request,
                                                    khaoz_tiles_walk_candidate* candidates, std::uint32_t capacity,
                                                    std::uint32_t* required, khaoz_tiles_product_outcome* outcome) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto* held = static_cast<const held_tile_queries*>(view);
        const std::array inputs{output_range(held), output_range(request)};
        const std::array outputs{output_range(candidates, capacity)};
        if (!clear_product_records(inputs, outputs, required, outcome) || !held->has_catalog())
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (const auto status = check_descriptor(request); status != KHAOZ_OK)
            return status;
        product_outcome failure;
        const auto hits =
            walk_ray_candidates(scope, held->read(), held->surface_reach(), kernel_request(*request), failure);
        if (failure.failed()) {
            *outcome = outcome_record(failure);
            return KHAOZ_OK;
        }
        if (!std::in_range<std::uint32_t>(hits.size()))
            return KHAOZ_ERROR_UNSUPPORTED;
        *required = static_cast<std::uint32_t>(hits.size());
        if (hits.size() > capacity)
            return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        if (!hits.empty())
            std::ranges::transform(hits, std::span(candidates, capacity).begin(), [](const walk_ray_candidate& hit) {
                return khaoz_tiles_walk_candidate{result_record(hit.hit),
                                                  hit.object_id,
                                                  {hit.region.rx, hit.region.rz},
                                                  hit.object_slot,
                                                  hit.surface_slot};
            });
        return KHAOZ_OK;
    });
}
