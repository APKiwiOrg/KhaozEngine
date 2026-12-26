#pragma once

#include "frame_math.hpp"
#include "khaoz/khaoz_render.h"

#include <array>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <vector>

namespace khaoz::render {

// A 96-byte skinned vertex whose bone indices are already palette slots, so the deform neither converts nor checks one.
struct rest_vertex {
    frame_vec3 position;
    frame_vec3 normal;
    frame_vec4 color;
    std::array<float, 2> uv;
    std::array<uint32_t, 4> bones;
    frame_vec4 weights;
    frame_vec4 tangent;
};

static_assert(sizeof(rest_vertex) == 96);

struct deformed_vertex {
    frame_vec3 position;
    frame_vec3 normal;
    frame_vec4 color;
    std::array<float, 2> uv;
    frame_vec4 tangent;
};

static_assert(sizeof(deformed_vertex) == 64);

// The CPU copy of a skinned mesh's vertices.
class rest_pose {
  public:
    rest_pose() = default;
    explicit rest_pose(std::span<const std::byte> vertices);

    [[nodiscard]] std::span<const rest_vertex> vertices() const noexcept { return vertices_; }
    // The first vertex that needs a bone past every palette. Managed throws when it deforms one.
    [[nodiscard]] std::optional<uint32_t> first_unposable() const noexcept { return first_unposable_; }

  private:
    std::vector<rest_vertex> vertices_;
    std::optional<uint32_t> first_unposable_;
};

// Writes one vertex for each vertex at rest. A slot past the given bones is an identity bone.
void deform_skin(const rest_pose& rest, std::span<const khaoz_render_bone_matrix> bones, bool fused,
                 std::span<deformed_vertex> deformed) noexcept;

struct skin_placement {
    std::span<const float, 16> world;
    bool fused;
};

// Writes where the bones and the world put each vertex at rest, for the bones as in deform_skin.
void place_rest(const rest_pose& rest, std::span<const khaoz_render_bone_matrix> bones, const skin_placement& placement,
                std::span<frame_vec3> positions) noexcept;
// Writes where the world puts vertices that are deformed already.
void place_deformed(std::span<const deformed_vertex> deformed, const skin_placement& placement,
                    std::span<frame_vec3> positions) noexcept;

} // namespace khaoz::render
