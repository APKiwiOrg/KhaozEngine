#include "clearance_solid.hpp"

#include "common/fp_scope.hpp"
#include "tile_math.hpp"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <limits>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

constexpr float unbounded = std::numeric_limits<float>::infinity();

/// How far a coordinate may stray past a cell edge and still count as on it, in cells.
constexpr double edge_slack = 1e-4;

double count_axis(float extent, float cell_size) noexcept {
    return std::max(1.0, std::ceil(double{extent} / double{cell_size} - edge_slack));
}

/// The grid along x or z.
struct grid_axis {
    float lowest, cell_size;
    std::int32_t cells;
};

/// In cells from the lowest edge.
double position_on(const grid_axis& axis, float coordinate) noexcept {
    return double{coordinate - axis.lowest} / double{axis.cell_size};
}

/// A coordinate past either end counts for the cell at that end. NaN gives zero, as in .NET 10.
std::int32_t cell_under(const grid_axis& axis, float coordinate) noexcept {
    const double cell = std::floor(position_on(axis, coordinate) + edge_slack);
    if (!(cell > 0.0))
        return 0;
    return cell < static_cast<double>(axis.cells) ? static_cast<std::int32_t>(cell) : axis.cells - 1;
}

std::optional<std::int32_t> find_cell(const grid_axis& axis, float coordinate) noexcept {
    const double position = position_on(axis, coordinate);
    if (position >= -edge_slack && position <= static_cast<double>(axis.cells) + edge_slack)
        return cell_under(axis, coordinate);
    return std::nullopt;
}

/// Turns zero for an empty cell and infinity for a filled one into the chamfer distance to an empty cell, in cells.
/// The outer ring of the grid has to be empty.
void measure_distances(std::vector<float>& distances, std::size_t width) {
    const float diagonal = std::sqrt(2.0F);
    const auto shorten = [&](std::size_t cell, const auto& neighbour) {
        float& distance = distances[cell];
        if (distance != 0.0F)
            distance = std::min({distance, neighbour(1) + 1.0F, neighbour(width) + 1.0F,
                                 neighbour(width + 1) + diagonal, neighbour(width - 1) + diagonal});
    };
    const auto last_row = distances.size() - width;
    for (auto cell = width; cell < last_row; ++cell)
        shorten(cell, [&](std::size_t apart) { return distances[cell - apart]; });
    for (auto cell = last_row; cell-- > width;)
        shorten(cell, [&](std::size_t apart) { return distances[cell + apart]; });
}

} // namespace

solid_grid lay_out_solid(const fp::FpScope& scope, const clearance_mesh& mesh, float cell_size) noexcept {
    if (!(cell_size >= min_solid_cell && cell_size <= max_solid_cell))
        return {solid_fault::cell_size};
    const auto &low = mesh.lowest(), &high = mesh.highest();
    const double cells_x = count_axis(high.x - low.x, cell_size), cells_z = count_axis(high.z - low.z, cell_size);
    const double total = cells_x * cells_z;
    if (total > double{max_solid_cells})
        return {solid_fault::too_many_cells,
                total < 0x1p63 ? static_cast<std::int64_t>(total) : std::numeric_limits<std::int64_t>::max()};
    const auto requested = static_cast<std::int64_t>(total);
    if (!count_samples(scope, mesh, cell_size / 2.0F))
        return {solid_fault::too_many_samples, requested};
    return {solid_fault::none, requested, static_cast<std::int32_t>(cells_x), static_cast<std::int32_t>(cells_z)};
}

solid_result build_solid(const fp::FpScope& scope, const clearance_mesh& mesh, float cell_size) {
    const auto [fault, requested, cells_x, cells_z] = lay_out_solid(scope, mesh, cell_size);
    if (fault != solid_fault::none)
        return {std::nullopt, fault, requested};

    clearance_solid solid;
    solid.cell_size_ = cell_size;
    solid.lowest_ = mesh.lowest();
    solid.cells_x_ = cells_x;
    solid.cells_z_ = cells_z;
    const auto row = static_cast<std::size_t>(cells_x);
    solid.columns_.assign(row * static_cast<std::size_t>(cells_z), {-unbounded, 0.0F});
    const grid_axis along_x{solid.lowest_.x, cell_size, cells_x}, along_z{solid.lowest_.z, cell_size, cells_z};
    for_each_sample(scope, mesh, cell_size / 2.0F, [&](const vec3& sample) {
        const auto x = static_cast<std::size_t>(cell_under(along_x, sample.x));
        const auto z = static_cast<std::size_t>(cell_under(along_z, sample.z));
        float& top = solid.columns_[z * row + x].top;
        top = std::max(top, sample.y);
    });

    const auto width = row + 2;
    std::vector<float> distances(width * (static_cast<std::size_t>(cells_z) + 2));
    const auto padded = [&](std::size_t cell) { return (cell / row + 1) * width + cell % row + 1; };
    for (std::size_t cell = 0; cell < solid.columns_.size(); ++cell)
        if (solid.columns_[cell].top != -unbounded)
            distances[padded(cell)] = unbounded;
    measure_distances(distances, width);
    // A filled cell is at least one cell away from an empty one, so the managed floor of zero never applies.
    for (std::size_t cell = 0; cell < solid.columns_.size(); ++cell)
        if (const float distance = distances[padded(cell)]; distance != 0.0F)
            solid.columns_[cell].planar_depth = distance * cell_size - cell_size / 2.0F;
    return {std::move(solid), solid_fault::none, requested};
}

float depth_at(const fp::FpScope&, const clearance_solid& solid, const vec3& local) noexcept {
    const auto x = find_cell({solid.lowest_.x, solid.cell_size_, solid.cells_x_}, local.x);
    const auto z = find_cell({solid.lowest_.z, solid.cell_size_, solid.cells_z_}, local.z);
    if (!x || !z)
        return 0.0F;
    const auto cell = static_cast<std::size_t>(*z) * static_cast<std::size_t>(solid.cells_x_);
    const auto [top, planar_depth] = solid.columns_[cell + static_cast<std::size_t>(*x)];
    const float base = solid.lowest_.y;
    if (top == -unbounded || local.y < base || local.y >= top)
        return 0.0F;
    return minimum_f32(minimum_f32(top - local.y, local.y - base), planar_depth);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The mask follows what both products share.
geometry_result prepare_clearance_geometry(const fp::FpScope& scope, mesh_view input, float cell_size,
                                           std::uint8_t products) {
    geometry_result result{validate_mesh(scope, input), std::nullopt, std::nullopt};
    if (const auto& mesh = result.mesh.mesh; mesh) {
        if ((products & samples_product) != 0)
            result.samples = sample_mesh(scope, *mesh, cell_size);
        if ((products & solid_product) != 0)
            result.solid = build_solid(scope, *mesh, cell_size);
    }
    return result;
}

} // namespace khaoz::worlddata::tiles
