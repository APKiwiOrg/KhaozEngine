#include "khaoz/worlddata/terrain_read.hpp"

#include "abi/abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "sculpt.hpp"

#include <bit>
#include <cmath>
#include <limits>
#include <set>

namespace khaoz::worlddata::terrain {
namespace {

constexpr uint16_t chunk_product_kind = 3;
constexpr auto sample_bytes = sizeof(float) + sizeof(vec3) + sizeof(biome_weights);
constexpr auto max_samples = static_cast<std::size_t>(std::numeric_limits<std::ptrdiff_t>::max()) / sample_bytes;

product_key chunk_key(chunk_grid_request request) noexcept {
    return {config_key.area, chunk_product_kind, request.origin_cell_x, request.origin_cell_z, request.resolution};
}

struct chunk_positions {
    chunk_grid_request request;
    point origin;

    template <class Visit> void for_each(Visit visit) const {
        const auto resolution = static_cast<float>(request.resolution);
        const auto scale = request.metres_per_origin_cell;
        for (uint32_t iz = 0; iz <= request.resolution; ++iz) {
            const float z = origin.z + (static_cast<float>(iz) / resolution) * scale;
            for (uint32_t ix = 0; ix <= request.resolution; ++ix) {
                const float x = origin.x + (static_cast<float>(ix) / resolution) * scale;
                visit(point{x, z});
            }
        }
    }
};

std::vector<block_key> chunk_inputs(const chunk_positions& positions, float cell_size) {
    if (cell_size <= 0.0f)
        return {config_key, sculpt_metadata_key};

    std::set<block_key> inputs{config_key, sculpt_metadata_key};
    const auto track_sculpt = [&](point position) {
        const auto keys = sculpt_input_tiles(position, cell_size);
        inputs.insert(keys.begin(), keys.end());
    };
    positions.for_each([&](point position) {
        track_sculpt(position);
        for (const auto tap : normal_taps(position, cell_size))
            track_sculpt(tap);
    });
    return {inputs.begin(), inputs.end()};
}

} // namespace

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Chunk keys use the origin X, Z order.
void chunk_sample_cache::retire(int32_t x, int32_t z, uint32_t resolution) {
    products_.retire<chunk_sample_grid>(chunk_key({x, z, scale_, resolution}));
}

khaoz_status read_chunk_samples(chunk_sample_cache& cache, const version_lease& snapshot, chunk_grid_request request,
                                std::shared_ptr<const chunk_sample_grid>& result,
                                chunk_sample_refusal& refusal) noexcept {
    const fp::FpScope scope;
    refusal = {};
    const auto reject = [&](chunk_sample_refusal_reason reason) {
        refusal = {request, reason};
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    };

    const auto status = abi::guard([&]() -> khaoz_status {
        const auto scale = request.metres_per_origin_cell;
        const point origin{static_cast<float>(request.origin_cell_x) * scale,
                           static_cast<float>(request.origin_cell_z) * scale};
        if (!(scale > 0.0f) || scale != cache.scale_ || !std::isfinite(scale) || !std::isfinite(origin.x) ||
            !std::isfinite(origin.z) || !std::isfinite(origin.x + scale) || !std::isfinite(origin.z + scale))
            return reject(chunk_sample_refusal_reason::InvalidScale);

        const auto cols = static_cast<uint64_t>(request.resolution) + 1;
        if (request.resolution == 0 || cols > max_samples / cols)
            return reject(chunk_sample_refusal_reason::InvalidResolution);

        if (!snapshot.get())
            return KHAOZ_ERROR_STALE_HANDLE;
        if (!snapshot->find(config_key))
            return reject(chunk_sample_refusal_reason::MissingConfig);
        if (!cache.products_.bind_lineage(*snapshot))
            return KHAOZ_ERROR_WRONG_OWNER;

        const auto count = static_cast<std::size_t>(cols * cols);
        const auto cell_size = sculpt_cell_size(*snapshot);
        const chunk_positions positions{request, origin};
        result = cache.products_.get_or_build<chunk_sample_grid>(
            chunk_key(request), std::bit_cast<uint32_t>(cell_size), *snapshot,
            [&] { return chunk_inputs(positions, cell_size); },
            [&](const version& source, uint64_t generation) {
                auto grid = std::make_shared<chunk_sample_grid>();
                grid->request_ = request;
                grid->generation_ = generation;
                grid->heights_.reserve(count);
                grid->normals_.reserve(count);
                grid->weights_.reserve(count);
                positions.for_each([&](point position) {
                    grid->heights_.push_back(sample_height(scope, source, position.x, position.z));
                    grid->normals_.push_back(sample_normal(scope, source, position.x, position.z));
                    grid->weights_.push_back(sample_biomes(scope, source, position.z));
                });
                return grid;
            });
        return KHAOZ_OK;
    });
    if (status != KHAOZ_OK)
        result.reset();
    return status;
}

} // namespace khaoz::worlddata::terrain
