#include "prop_cluster.hpp"

#include "../outline_position_table.hpp"
#include "common/fp_scope.hpp"

#include <array>
#include <bit>
#include <cmath>
#include <cstddef>
#include <cstring>
#include <limits>

extern "C" {
float cr_sinf(float value);
float cr_cosf(float value);
}

namespace khaoz::render::producers {
namespace {

static_assert(sizeof(model_vertex) == sizeof(khaoz_producers_model_vertex));

model_vertex read_vertex(const khaoz_producers_prop_mesh& mesh, std::uint32_t at) noexcept {
    return std::bit_cast<model_vertex>(mesh.vertices[at]);
}

/// Scale, turn and move of one placement, with the bits of KhaozEngine.Native.PortableTurn.
class prop_pose {
  public:
    explicit prop_pose(const khaoz_producers_prop_placement& placement) noexcept
        : sin_(cr_sinf(placement.yaw)), cos_(cr_cosf(placement.yaw)), scale_(placement.scale),
          scaled_sin_(placement.scale * sin_), scaled_cos_(placement.scale * cos_),
          at_{placement.position[0], placement.position[1], placement.position[2]} {}

    [[nodiscard]] model_vertex place(model_vertex vertex) const noexcept {
        const auto p = vertex.position;
        const auto n = vertex.normal;
        vertex.position = {p.x * scaled_cos_ + p.z * scaled_sin_ + at_.x, p.y * scale_ + at_.y,
                           p.x * -scaled_sin_ + p.z * scaled_cos_ + at_.z};
        vertex.normal = normalize({n.x * cos_ + n.z * sin_, n.y, n.x * -sin_ + n.z * cos_});
        vertex.tangent = {};
        return vertex;
    }

  private:
    float sin_, cos_;
    float scale_, scaled_sin_, scaled_cos_;
    xyz at_;
};

/// The managed cast to a 32-bit integer, which saturates and sends NaN to zero.
std::uint32_t cell_lane(float position, float cell) noexcept {
    constexpr float limit = 2147483648.0F;
    const float floored = std::floor(position / cell);
    std::int32_t lane = 0;
    if (floored >= limit)
        lane = std::numeric_limits<std::int32_t>::max();
    else if (floored < -limit)
        lane = std::numeric_limits<std::int32_t>::min();
    else if (!std::isnan(floored))
        lane = static_cast<std::int32_t>(floored);
    return std::bit_cast<std::uint32_t>(lane);
}

/// The vertices of one cell, which become their mean.
struct prop_cell {
    outline_position key;
    xyz position{};
    xyz normal{};
    std::array<float, 4> color{};
    std::uint32_t count = 0;

    void add(const model_vertex& vertex) noexcept {
        position = position + vertex.position;
        normal = normal + vertex.normal;
        for (std::size_t i = 0; i < color.size(); ++i)
            color[i] += vertex.color[i];
        ++count;
    }

    [[nodiscard]] model_vertex mean() const noexcept {
        const float share = 1.0F / static_cast<float>(count);
        model_vertex vertex{};
        vertex.position = position * share;
        const auto turned = normal * share;
        vertex.normal = dot(turned, turned) > 1e-8F ? normalize(turned) : xyz{0.0F, 1.0F, 0.0F};
        for (std::size_t i = 0; i < color.size(); ++i)
            vertex.color[i] = color[i] * share;
        return vertex;
    }
};

/// Hands every placed vertex and every merged corner on, in the order of the placements.
template <class Vertex, class Corner>
std::uint64_t merge(const prop_cluster_input& input, const Vertex& add_vertex, const Corner& add_corner) {
    std::uint64_t dropped = 0;
    std::uint32_t base = 0;
    for (const auto& placement : input.placements) {
        const auto& mesh = input.meshes[placement.mesh];
        if (mesh.vertex_count == 0)
            continue;
        const prop_pose pose(placement);
        for (std::uint32_t i = 0; i < mesh.vertex_count; ++i)
            add_vertex(pose.place(read_vertex(mesh, i)));
        const std::span corners(mesh.indices, mesh.index_count);
        for (const auto corner : corners) {
            const bool known = corner < mesh.vertex_count;
            dropped += known ? 0 : 1;
            add_corner(base + (known ? corner : 0));
        }
        base += mesh.vertex_count;
    }
    return dropped;
}

prop_cluster_mesh thin(const prop_cluster_input& input, const prop_cluster_totals& totals) {
    const auto vertex_count = static_cast<std::size_t>(totals.vertices);
    outline_position_table table(vertex_count);
    std::vector<prop_cell> cells;
    std::vector<std::uint32_t> cell_of;
    cell_of.reserve(vertex_count);
    prop_cluster_mesh mesh;
    // The merge has one index list, so a triangle may take its corners from two sources that do not end on one.
    std::array<std::uint32_t, 3> triangle{};
    std::size_t corners = 0;
    mesh.dropped_corners = merge(
        input,
        [&](const model_vertex& vertex) {
            const auto& at = vertex.position;
            const outline_position key{cell_lane(at.x, input.cell), cell_lane(at.y, input.cell),
                                       cell_lane(at.z, input.cell)};
            const auto next = static_cast<std::uint32_t>(cells.size());
            const auto cell = table.resolve(key, next, cells);
            if (cell == next)
                cells.push_back({key});
            cells[cell].add(vertex);
            cell_of.push_back(cell);
        },
        [&](std::uint32_t corner) {
            triangle[corners++] = cell_of[corner];
            if (corners != triangle.size())
                return;
            corners = 0;
            const auto [a, b, c] = triangle;
            if (a != b && b != c && a != c)
                mesh.indices.insert(mesh.indices.end(), triangle.begin(), triangle.end());
        });
    mesh.vertices.reserve(cells.size());
    for (const auto& cell : cells)
        mesh.vertices.push_back(cell.mean());
    return mesh;
}

} // namespace

prop_cluster_totals count_props(const prop_cluster_input& input) noexcept {
    prop_cluster_totals totals{};
    for (const auto& placement : input.placements) {
        const auto& mesh = input.meshes[placement.mesh];
        if (mesh.vertex_count == 0)
            continue;
        totals.vertices += mesh.vertex_count;
        totals.indices += mesh.index_count;
    }
    return totals;
}

prop_cluster_mesh merge_props(const fp::FpScope&, const prop_cluster_input& input, const prop_cluster_totals& totals) {
    if (input.cell > 0.0F)
        return thin(input, totals);
    prop_cluster_mesh mesh;
    mesh.vertices.reserve(static_cast<std::size_t>(totals.vertices));
    mesh.indices.reserve(static_cast<std::size_t>(totals.indices));
    mesh.dropped_corners = merge(
        input, [&](const model_vertex& vertex) { mesh.vertices.push_back(vertex); },
        [&](std::uint32_t corner) { mesh.indices.push_back(corner); });
    return mesh;
}

mesh_facts facts_of(std::span<const model_vertex> vertices) noexcept {
    if (vertices.empty())
        return {{}, {}, true};
    constexpr float largest = std::numeric_limits<float>::max();
    mesh_facts facts{{largest, largest, largest}, {-largest, -largest, -largest}, true};
    for (const auto& vertex : vertices) {
        const auto& at = vertex.position;
        facts.min = {managed_min(facts.min.x, at.x), managed_min(facts.min.y, at.y), managed_min(facts.min.z, at.z)};
        facts.max = {managed_max(facts.max.x, at.x), managed_max(facts.max.y, at.y), managed_max(facts.max.z, at.z)};
        facts.finite = facts.finite && std::isfinite(vertex.normal.x) && std::isfinite(vertex.color[0]) &&
                       std::isfinite(vertex.uv[0]) && std::isfinite(vertex.tangent[0]);
    }
    return facts;
}

} // namespace khaoz::render::producers
