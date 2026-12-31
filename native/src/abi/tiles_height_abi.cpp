#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_query_io.hpp"
#include "worlddata/tiles/ground_height.hpp"
#include "worlddata/tiles/walk_queries.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <functional>
#include <memory>
#include <span>

namespace {
using khaoz::worlddata::version;
using namespace khaoz::worlddata::tiles;

template <auto Height>
void read_heights(const khaoz::fp::FpScope& scope, const product_view& view, std::int32_t plane,
                  std::span<const khaoz_tiles_height_point> points, std::span<khaoz_tiles_height_result> heights,
                  product_outcome& outcome) {
    for (std::size_t i = 0; i < points.size(); ++i) {
        const auto point = points[i];
        const auto answer = Height(scope, view, {point.world_x, point.world_z, plane}, outcome);
        if (outcome.failed())
            return;
        heights[i] = result_record(answer);
    }
}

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

khaoz_status KHAOZ_CALL khaoz_tiles_read_heights(khaoz_worldstore_token lease, const khaoz_tiles_read_context* context,
                                                 // NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Wire widths.
                                                 std::uint32_t kind, std::int32_t plane,
                                                 const khaoz_tiles_height_point* points, std::uint32_t count,
                                                 khaoz_tiles_height_result* heights,
                                                 khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(context), output_range(points, count)};
        const std::array destinations{output_range(heights, count)};
        if (!clear_product_records(inputs, destinations, outcome, refusal) || kind > KHAOZ_TILES_HEIGHT_WALK)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto height_kind = static_cast<khaoz_tiles_height_kind>(kind);
        const auto need = height_kind == KHAOZ_TILES_HEIGHT_WALK ? product_need::catalog : product_need::world;
        const auto evaluate = [&](const std::shared_ptr<const version>& owner, product_outcome& failure) {
            const auto view = product_view_of(*owner, need);
            const std::span source(points, count);
            const std::span destination(heights, count);
            switch (height_kind) {
            case KHAOZ_TILES_HEIGHT_LATTICE:
                read_heights<bilinear_height>(scope, view, plane, source, destination, failure);
                break;
            case KHAOZ_TILES_HEIGHT_DRAWN:
                read_heights<drawn_height>(scope, view, plane, source, destination, failure);
                break;
            case KHAOZ_TILES_HEIGHT_WALK:
                read_heights<walk_height>(scope, view, plane, source, destination, failure);
                break;
            }
            return KHAOZ_OK;
        };
        return read_product({lease, context, need}, *outcome, *refusal, evaluate, std::identity{});
    });
}
