#pragma once

#include "geometry_vertex.hpp"
#include "render/frame_math.hpp"
#include "weld_slots.hpp"
#include "work.hpp"

#include <array>
#include <cstdint>
#include <vector>

namespace khaoz::render::gltf {

struct rigid_mesh {
    std::vector<geometry_vertex> vertices;
    std::vector<std::uint32_t> indices;
};

class weld_mesh {
  public:
    explicit weld_mesh(work_count& work) : slots_(work) {}

    void add(const std::array<mesh_corner, 3>& triangle);
    [[nodiscard]] rigid_mesh finish();

  private:
    struct directions {
        frame_vec3 tangent{};
        frame_vec3 bitangent{};
    };

    struct vertex_state {
        directions sums;
        bool has_normal;
        bool has_tangent;
        bool has_color;
    };

    [[nodiscard]] static directions face_directions(const std::array<mesh_corner, 3>& triangle) noexcept;
    [[nodiscard]] static frame_vec4 tangent(const geometry_vertex& value, const vertex_state& state) noexcept;
    std::uint32_t resolve(const mesh_corner& corner, frame_vec3 face_normal, const directions& face);

    weld_slots slots_;
    std::vector<vertex_state> state_;
    rigid_mesh mesh_;
};

} // namespace khaoz::render::gltf
