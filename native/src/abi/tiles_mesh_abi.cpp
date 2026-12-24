#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_product_io.hpp"
#include "worlddata/tiles/ground_mesh.hpp"

#include <algorithm>
#include <array>
#include <vector>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

std::vector<khaoz_tiles_vec3> position_records(const std::vector<vec3>& positions) {
    std::vector<khaoz_tiles_vec3> records(positions.size());
    std::ranges::transform(positions, records.begin(),
                           [](const vec3& at) { return khaoz_tiles_vec3{at.x, at.y, at.z}; });
    return records;
}
} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_read_ground_mesh(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, khaoz_tiles_region_coord region,
    int32_t plane, const khaoz_tiles_mesh_buffers* buffers, khaoz_tiles_mesh_counts* counts,
    khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(context), output_range(buffers)};
        std::array<output_range, 2> destinations;
        if (inputs.back().valid)
            destinations = {output_range(buffers->positions, buffers->position_capacity),
                            output_range(buffers->indices, buffers->index_capacity)};
        if (!clear_product_records(inputs, destinations, counts, outcome, refusal))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto evaluate = [&](const std::shared_ptr<const version>& owner, product_outcome& failure) {
            return build_ground_mesh(scope, *owner, {region.rx, region.rz}, plane, failure);
        };
        const auto deliver = [&](const ground_mesh& mesh) {
            const auto positions = position_records(mesh.positions);
            return copy_product({{positions,
                                  buffers->positions,
                                  buffers->position_capacity,
                                  {counts->positions_written, counts->positions_required}},
                                 {mesh.indices,
                                  buffers->indices,
                                  buffers->index_capacity,
                                  {counts->indices_written, counts->indices_required}}});
        };
        return read_product({lease, context, product_need::world}, *outcome, *refusal, evaluate, deliver);
    });
}
