#pragma once

#include "geometry_vertex.hpp"
#include "tangent_directions.hpp"
#include "weld_slots.hpp"
#include "work.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <vector>

namespace khaoz::render::gltf {

struct rigid_mesh {
    std::vector<geometry_vertex> vertices;
    std::vector<std::uint32_t> indices;
};

class weld_mesh {
  public:
    weld_mesh(work_count& work, weld_budget& budget) : slots_(work, budget) {}

    void add(const std::array<mesh_corner, 3>& triangle);
    [[nodiscard]] rigid_mesh finish();
    [[nodiscard]] std::size_t corner_count() const noexcept { return mesh_.indices.size(); }

  private:
    struct vertex_state {
        tangent_directions sums;
        bool has_normal;
        bool has_tangent;
        bool has_color;
    };

    std::uint32_t resolve(const mesh_corner& corner, frame_vec3 face_normal, const tangent_directions& face);

    weld_slots slots_;
    std::vector<vertex_state> state_;
    rigid_mesh mesh_;
};

} // namespace khaoz::render::gltf
