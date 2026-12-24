#pragma once

#include "common/fp_scope.hpp"
#include "tiles_product_io.hpp"
#include "worlddata/tiles/ground_lattice.hpp"
#include "worlddata/tiles/ground_ray.hpp"

#include <array>
#include <cstdint>
#include <memory>

namespace khaoz::worlddata::tiles {

[[nodiscard]] inline height_request kernel_request(const khaoz_tiles_height_request& request) noexcept {
    return {request.world_x, request.world_z, request.plane};
}

[[nodiscard]] inline ray_request kernel_request(const khaoz_tiles_ray_request& request) noexcept {
    const auto vector = [](const khaoz_tiles_vec3& value) { return vec3{value.x, value.y, value.z}; };
    return {request.plane, vector(request.origin), vector(request.direction), request.max_metres};
}

[[nodiscard]] inline khaoz_tiles_height_result result_record(const height_result& height) noexcept {
    return {height.metres, static_cast<std::uint8_t>(height.found ? 1 : 0), {}};
}

[[nodiscard]] inline khaoz_tiles_ray_hit result_record(const ray_hit& hit) noexcept {
    return {{hit.tile.x, hit.tile.z, hit.tile.plane},
            {hit.point.x, hit.point.y, hit.point.z},
            hit.distance_metres,
            static_cast<std::uint8_t>(hit.found ? 1 : 0),
            {}};
}

/// Answers one height or ray request with a kernel. A miss delivers its clear result.
template <class Request, class Result, class Kernel>
[[nodiscard]] khaoz_status answer_query(const fp::FpScope& scope, const product_request& source, const Request* request,
                                        Result* result, khaoz_tiles_product_outcome* outcome,
                                        khaoz_tiles_refusal* refusal, Kernel kernel) {
    const std::array inputs{output_range(source.context), output_range(request)};
    if (!clear_product_records(inputs, {}, result, outcome, refusal))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (const auto status = check_descriptor(request); status != KHAOZ_OK)
        return status;
    const auto evaluate = [&](const std::shared_ptr<const version>& owner, product_outcome& failure) {
        return kernel(scope, *owner, kernel_request(*request), failure);
    };
    const auto deliver = [&](const auto& answer) -> khaoz_status {
        *result = result_record(answer);
        return KHAOZ_OK;
    };
    return read_product(source, *outcome, *refusal, evaluate, deliver);
}

} // namespace khaoz::worlddata::tiles
