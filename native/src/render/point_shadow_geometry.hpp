#pragma once

#include "frame_math.hpp"
#include "point_light_images.hpp"

#include <array>
#include <cstddef>
#include <cstdint>

namespace khaoz::render {

inline constexpr uint32_t point_shadow_faces = 6;
inline constexpr uint32_t point_shadow_row_limit = 256;

struct point_shadow_box {
    frame_vec3 minimum{};
    frame_vec3 maximum{};

    [[nodiscard]] bool has_volume() const noexcept;
};

struct point_shadow_shape {
    frame_vec3 center{};
    float radius{};
    float near_radius{};
    point_shadow_box exclusion{};
    bool boxed{};
};

struct point_shadow_request {
    const point_shadow_source* source{};
    point_shadow_shape absolute;
    point_shadow_shape relative;
    int64_t key{};
    float distance_squared{};
    int row{-1};
    int transient_row{-1};
    uint64_t signature{};
    bool touches_moving{};
    bool touches_skinned{};

    [[nodiscard]] bool is_static() const noexcept {
        return source->light.shadow_mode == KHAOZ_RENDER_POINT_SHADOW_STATIC;
    }
};

point_shadow_request make_point_shadow_request(const point_shadow_source& source,
                                               const khaoz_render_frame_view& view) noexcept;
int compare_shadow_distance(float a, float b) noexcept;
// Static requests first by key, then dynamic ones by distance.
bool point_request_less(const point_shadow_request& a, const point_shadow_request& b) noexcept;
bool valid_point_shadow_settings(const khaoz_render_point_shadow_settings& settings) noexcept;

struct point_face_cell {
    uint32_t face;
    uint32_t row;
    uint32_t rows;
    uint32_t resolution;
};

using point_face_image = std::array<float, 64>;
inline constexpr std::size_t point_face_interior_offset = 144 / sizeof(float);
point_face_image pack_point_shadow_face(const point_shadow_shape& shape, point_face_cell cell, frame_vec3 origin,
                                        float projection_scale, bool fused) noexcept;

} // namespace khaoz::render
