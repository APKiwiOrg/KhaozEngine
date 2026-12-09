#pragma once

#include "khaoz/khaoz_render.h"

#include <array>
#include <optional>

namespace khaoz::render {

using cascade_vec = std::array<float, 3>;
using cascade_matrix = std::array<float, 16>;
inline constexpr cascade_matrix cascade_matrix_identity{1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1};

cascade_vec operator+(cascade_vec a, cascade_vec b) noexcept;
cascade_vec operator-(cascade_vec a, cascade_vec b) noexcept;
cascade_vec operator*(cascade_vec vector, float scale) noexcept;

float cascade_length(cascade_vec vector) noexcept;
cascade_vec cascade_transform(cascade_vec point, const cascade_matrix& matrix, bool fused) noexcept;
struct cascade_atlas_column {
    uint32_t index;
    uint32_t count;
};

cascade_matrix cascade_column(const cascade_matrix& matrix, cascade_atlas_column column, bool fused) noexcept;
float cascade_texel_size(float radius, uint32_t resolution) noexcept;
struct cascade_distances {
    float near_distance;
    float far_distance;
};

std::array<float, KHAOZ_RENDER_MAX_CASCADES> cascade_splits(uint32_t count, cascade_distances distances) noexcept;
bool adopt_cascade_light(cascade_vec held, cascade_vec live, float radius, uint32_t resolution, float caster_height,
                         float budget) noexcept;

struct cascade_fits {
    std::array<cascade_matrix, KHAOZ_RENDER_MAX_CASCADES> matrices{};
    std::array<float, KHAOZ_RENDER_MAX_CASCADES> radii{};
    uint32_t count{};
};

struct cascade_light_basis {
    cascade_vec live{};
    cascade_vec direction{};
    cascade_matrix rotation{};
    cascade_matrix inverse{};
};

cascade_fits fit_directional_cascades(const khaoz_render_shadow_settings& settings, const khaoz_render_frame_view& view,
                                      const khaoz_render_shadow_capture& capture, cascade_vec live_light,
                                      std::optional<cascade_light_basis>& held_light);

class cascade_cull {
  public:
    cascade_cull() = default;
    cascade_cull(const cascade_matrix& matrix, uint32_t resolution) noexcept;
    [[nodiscard]] bool intersects(cascade_vec center, float radius) const noexcept;

  private:
    std::array<cascade_vec, 3> gradients_{};
    cascade_vec offset_{};
    cascade_vec scale_{};
    float limit_{};
};

} // namespace khaoz::render
