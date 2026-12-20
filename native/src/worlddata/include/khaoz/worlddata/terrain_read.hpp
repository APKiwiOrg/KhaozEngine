#pragma once

#include "common/fp_scope.hpp"
#include "worlddata/store/product_cache.hpp"
#include "worlddata/terrain/field.hpp"

#include <mutex>

namespace khaoz::worlddata::terrain {

struct chunk_grid_request {
    int32_t origin_cell_x;
    int32_t origin_cell_z;
    float metres_per_origin_cell;
    uint32_t resolution;
};

enum class chunk_sample_refusal_reason : uint8_t {
    None,
    InvalidScale,
    InvalidResolution,
    MissingConfig,
    ReentrantRead,
    RequiresManagedSampling
};

struct chunk_sample_refusal {
    chunk_grid_request request;
    chunk_sample_refusal_reason reason;
};

/// World X and Z of grid sample (ix, iz), in the float32 order the managed chunk builder uses.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Sample indices use the X, Z order of the grid.
point sample_position(const fp::FpScope& scope, chunk_grid_request request, uint32_t ix, uint32_t iz) noexcept;

class chunk_sample_cache;

struct chunk_sample_grid {
    uint64_t generation() const noexcept { return generation_; }
    chunk_grid_request grid() const noexcept { return request_; }
    std::span<const float> heights() const noexcept { return heights_; }
    std::span<const vec3> normals() const noexcept { return normals_; }
    std::span<const biome_weights> weights() const noexcept { return weights_; }

  private:
    friend khaoz_status read_chunk_samples(chunk_sample_cache&, const version_lease&, chunk_grid_request,
                                           std::shared_ptr<const chunk_sample_grid>&, chunk_sample_refusal&) noexcept;

    uint64_t generation_{};
    chunk_grid_request request_{};
    std::vector<float> heights_;
    std::vector<vec3> normals_;
    std::vector<biome_weights> weights_;
};

class chunk_sample_cache {
  public:
    explicit chunk_sample_cache(float metres_per_origin_cell) noexcept : scale_(metres_per_origin_cell) {}

    void retire(int32_t x, int32_t z, uint32_t resolution);

  private:
    friend khaoz_status read_chunk_samples(chunk_sample_cache&, const version_lease&, chunk_grid_request,
                                           std::shared_ptr<const chunk_sample_grid>&, chunk_sample_refusal&) noexcept;

    friend struct chunk_sample_cache_test_access;

    void (*wait_observer_)() noexcept = nullptr;

    struct flight;

    const float scale_;
    product_cache products_;
    std::mutex flights_mutex_;
    flight* flights_ = nullptr;
};

khaoz_status read_chunk_samples(chunk_sample_cache& cache, const version_lease& snapshot, chunk_grid_request request,
                                std::shared_ptr<const chunk_sample_grid>& result,
                                chunk_sample_refusal& refusal) noexcept;

} // namespace khaoz::worlddata::terrain
