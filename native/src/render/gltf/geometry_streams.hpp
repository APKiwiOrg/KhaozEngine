#pragma once

#include "accessor_layout.hpp"
#include "common/matrix_inverse.hpp"
#include "geometry_vertex.hpp"
#include "refusal.hpp"
#include "render/frame_math.hpp"
#include "tables.hpp"
#include "work.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <optional>
#include <span>
#include <utility>
#include <vector>

namespace khaoz::render::gltf {

struct accessor_stream {
    const checked_accessor* shape = nullptr;
    std::span<const std::uint32_t> sparse;

    [[nodiscard]] matrix_values matrix_at(std::uint32_t index) const;
    [[nodiscard]] frame_vec4 vector_at(std::uint32_t index) const;
    [[nodiscard]] std::uint32_t index_at(std::uint32_t index) const;
};

class geometry_streams {
  public:
    explicit geometry_streams(std::span<const checked_accessor> accessors, work_count& work)
        : accessors_(accessors), replacements_(accessors.size()), work_(work) {}

    [[nodiscard]] accessor_stream bind(accessor_index index);

  private:
    std::span<const checked_accessor> accessors_;
    std::vector<std::vector<std::uint32_t>> replacements_;
    work_count& work_;
};

struct corner_transform {
    matrix_values world;
    matrix_values normal;
    bool identity;
    std::uint32_t node = 0;
};

[[nodiscard]] corner_transform transform_for(const fp::FpScope& scope, const matrix_values& world,
                                             fp::runtime_math math) noexcept;

struct triangle_stream {
    accessor_stream index;
    std::uint32_t mode = 4;
    std::uint32_t count = 0;
    std::uint32_t triangle_count = 0;
    std::uint64_t vertices = std::numeric_limits<std::uint64_t>::max();
    subject at{};

    // The load has checked the index, but its bytes belong to the caller, who may have changed them since.
    [[nodiscard]] std::uint32_t vertex_at(std::uint32_t corner) const {
        const auto vertex = index.index_at(corner);
        if (vertex >= vertices)
            refuse(refusal_reason::index_past_vertices, at, vertex, vertices);
        return vertex;
    }
};

[[nodiscard]] triangle_stream bind_triangles(const primitive_row& primitive, geometry_streams& streams,
                                             std::uint32_t vertices, subject at);
[[nodiscard]] frame_vec4 base_color(const document_tables& tables, std::optional<material_index> material,
                                    std::span<const frame_vec4> supplied) noexcept;

struct primitive_stream {
    accessor_stream position;
    accessor_stream normal;
    accessor_stream uv;
    accessor_stream tangent;
    accessor_stream color;
    triangle_stream triangles;
    subject at{};
    frame_vec4 base_color{};

    [[nodiscard]] mesh_corner untransformed(std::uint32_t vertex) const;
    [[nodiscard]] mesh_corner corner(std::uint32_t vertex, const corner_transform& transform, bool fused) const;
};

[[nodiscard]] primitive_stream bind_primitive(const primitive_row& primitive, geometry_streams& streams, subject at,
                                              frame_vec4 base_color);

template <class Emit> void for_triangles(const triangle_stream& stream, Emit&& emit) {
    // A zero-filled index accessor cannot draw a triangle.
    if (stream.count < 3 || (stream.index.shape && !stream.index.shape->view))
        return;

    if (stream.mode == 4) {
        for (std::uint32_t i = 2; i < stream.count; i += 3) {
            const auto a = stream.vertex_at(i - 2), b = stream.vertex_at(i - 1), c = stream.vertex_at(i);
            if (a != b && a != c && b != c)
                emit(std::array{a, b, c});
        }
        return;
    }

    auto a = stream.vertex_at(0), b = stream.vertex_at(1);
    for (std::uint32_t i = 2; i < stream.count; ++i) {
        const auto c = stream.vertex_at(i);
        if (a != b && a != c && b != c)
            emit(stream.mode == 5 && i % 2 != 0 ? std::array{b, a, c} : std::array{a, b, c});
        if (stream.mode == 5)
            a = b;
        b = c;
    }
}

} // namespace khaoz::render::gltf
