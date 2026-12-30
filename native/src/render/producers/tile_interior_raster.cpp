#include "tile_interior_raster.hpp"

#include "../frame_math.hpp"
#include "common/fp_scope.hpp"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <limits>
#include <vector>

namespace khaoz::render::producers {
namespace {

constexpr std::int32_t slice_cells = 64;
constexpr float unroofed = std::numeric_limits<float>::infinity();

/// Cells from first up to end on both axes.
struct cell_range {
    std::int32_t x0, x1, z0, z1;

    [[nodiscard]] bool empty() const noexcept { return x0 >= x1 || z0 >= z1; }
    [[nodiscard]] cell_range within(const cell_range& outer) const noexcept {
        return {std::max(x0, outer.x0), std::min(x1, outer.x1), std::max(z0, outer.z0), std::min(z1, outer.z1)};
    }
};

struct ranged_triangle {
    cell_range cells;
    roof_triangle corners;
};

struct point {
    double x, y, z;
};
using polygon = std::array<point, 8>;

int clip(std::span<const point> input, polygon& output, double edge, bool x_axis, bool lower) noexcept {
    if (input.empty())
        return 0;
    const auto coordinate = [&](const point& at) { return x_axis ? at.x : at.z; };
    const auto inside = [&](double value) { return lower ? value >= edge : value <= edge; };
    int count = 0;
    auto previous = input.back();
    auto p = coordinate(previous);
    bool previous_inside = inside(p);
    for (const auto& current : input) {
        const auto q = coordinate(current);
        const bool current_inside = inside(q);
        if (previous_inside != current_inside) {
            const double t = (edge - p) / (q - p);
            output[static_cast<std::size_t>(count++)] = {x_axis ? edge : previous.x + t * (current.x - previous.x),
                                                         previous.y + t * (current.y - previous.y),
                                                         x_axis ? previous.z + t * (current.z - previous.z) : edge};
        }
        if (current_inside)
            output[static_cast<std::size_t>(count++)] = current;
        previous = current;
        p = q;
        previous_inside = current_inside;
    }
    return count;
}

/// The lowest height of the triangle over one cell, rounded down. Infinity when it does not reach the cell.
float lowest_over(const roof_triangle& corners, float x0, float z0, float x1, float z1) noexcept {
    polygon first{}, second{};
    for (std::size_t i = 0; i < corners.size(); ++i)
        first[i] = {corners[i][0], corners[i][1], corners[i][2]};
    const auto part = [](const polygon& from, int count) {
        return std::span<const point>(from.data(), static_cast<std::size_t>(count));
    };
    int count = clip(part(first, 3), second, x0, true, true);
    count = clip(part(second, count), first, x1, true, false);
    count = clip(part(first, count), second, z0, false, true);
    count = clip(part(second, count), first, z1, false, false);
    double minimum = std::numeric_limits<double>::infinity();
    for (const auto& at : part(first, count))
        minimum = std::min(minimum, at.y);
    const auto result = static_cast<float>(minimum);
    return static_cast<double>(result) > minimum ? std::nextafter(result, -unroofed) : result;
}

/// Searched against the decoded heights of the shader, including the rounded last centimetre step.
std::int32_t pack(float height, const interior_encoding& encoding) noexcept {
    std::int32_t low = 0, high = 65535;
    while (low < high) {
        const std::int32_t middle = low + (high - low + 1) / 2;
        const float decoded = encoding.base_y + encoding.step_y * static_cast<float>(middle);
        if (decoded <= height)
            low = middle;
        else
            high = middle - 1;
    }
    return low;
}

/// A span of metres along one axis.
struct metres {
    float low, high;
};

/// Cells of one axis from first up to end.
struct cells_along {
    std::int32_t first, end;
};

/// The lattice corners of one axis, and the cells of it that lie in a span.
class axis {
  public:
    axis(const fp::FpScope& scope, float minimum, const interior_window& window) {
        edges_.reserve(static_cast<std::size_t>(window.cells) + 1);
        for (std::int32_t i = 0; i <= window.cells; ++i)
            edges_.push_back(window_edge(scope, minimum, window.cell_metres, i));
    }

    [[nodiscard]] float edge(std::int32_t index) const noexcept { return edges_[static_cast<std::size_t>(index)]; }

    /// The cells that lie whole in the span, which is every cell that a rectangle covers.
    [[nodiscard]] cells_along covered(const metres& span) const noexcept {
        const auto begin = edges_.begin(), last = edges_.end() - 1;
        const auto first = static_cast<std::int32_t>(std::lower_bound(begin, last, span.low) - begin);
        const auto bound = static_cast<std::int32_t>(std::lower_bound(begin, last, span.high) - begin);
        const auto whole =
            static_cast<std::int32_t>(std::upper_bound(begin + 1, edges_.end(), span.high) - (begin + 1));
        return {first, std::min(bound, whole)};
    }

    /// The cells that the span reaches, touching edges included.
    [[nodiscard]] cells_along reached(const metres& span) const noexcept {
        const auto begin = edges_.begin(), last = edges_.end() - 1;
        const auto first = static_cast<std::int32_t>(std::lower_bound(begin + 1, edges_.end(), span.low) - (begin + 1));
        const auto end = static_cast<std::int32_t>(std::upper_bound(begin, last, span.high) - begin);
        return {first, end};
    }

  private:
    std::vector<float> edges_;
};

constexpr std::uint8_t occupied = 1, merged = 2, clamped_cell = 4;

struct cell_at {
    std::int32_t x, z;
};

/// One of the two big endian codes of a texel.
std::uint32_t read_code(std::span<const std::uint8_t> bytes) noexcept {
    return (std::uint32_t{bytes[0]} << 8U) | std::uint32_t{bytes[1]};
}

void write_code(std::span<std::uint8_t> bytes, std::uint32_t code) noexcept {
    bytes[0] = static_cast<std::uint8_t>(code >> 8U);
    bytes[1] = static_cast<std::uint8_t>(code);
}

/// Folds one room into the texels.
class composer {
  public:
    composer(const interior_encoding& encoding, const interior_window& window, std::span<std::uint8_t> texels)
        : encoding_(encoding), cells_(static_cast<std::size_t>(window.cells)), texels_(texels),
          flags_(cells_ * cells_) {}

    void take(const interior_room& room) noexcept {
        floor_y_ = room.floor_y;
        ceiling_y_ = room.ceiling_y;
        floor_ = static_cast<std::uint32_t>(pack(floor_y_, encoding_));
        ceiling_ = static_cast<std::uint32_t>(pack(ceiling_y_, encoding_));
    }

    /// The sample is the lowest roof over the cell, or infinity for the ceiling.
    void add(const cell_at& at, float sample) noexcept {
        const bool open = sample == unroofed;
        const float top_y = open ? ceiling_y_ : sample;
        if (top_y <= floor_y_)
            return;
        std::uint32_t floor = floor_;
        std::uint32_t top = open ? ceiling_ : static_cast<std::uint32_t>(pack(top_y, encoding_));
        const bool outside = floor_y_ < encoding_.base_y || top_y > encoding_.base_y + 65535.0F * encoding_.step_y;
        const auto cell = static_cast<std::size_t>(at.z) * cells_ + static_cast<std::size_t>(at.x);
        auto& flags = flags_[cell];
        const auto low = texels_.subspan(cell * 4, 2), high = texels_.subspan(cell * 4 + 2, 2);
        if (outside && (flags & clamped_cell) == 0) {
            flags |= clamped_cell;
            ++counts_.out_of_range_cells;
        }
        // Collapsed ends still count in a later union. Readers apply the empty span rule after every contribution.
        if ((flags & occupied) != 0) {
            floor = std::min(floor, read_code(low));
            top = std::max(top, read_code(high));
            if ((flags & merged) == 0) {
                flags |= merged;
                ++counts_.merged_cells;
            }
        }
        flags |= occupied;
        write_code(low, floor);
        write_code(high, top);
    }

    [[nodiscard]] interior_raster_counts counts() const noexcept { return counts_; }

  private:
    interior_encoding encoding_;
    std::size_t cells_;
    std::span<std::uint8_t> texels_;
    std::vector<std::uint8_t> flags_;
    float floor_y_ = 0.0F, ceiling_y_ = 0.0F;
    std::uint32_t floor_ = 0, ceiling_ = 0;
    interior_raster_counts counts_{};
};

} // namespace

std::array<float, 3> placed_roof::place(const worlddata::tiles::vec3& local) const noexcept {
    const auto world = render::transform({local.x, local.y, local.z, 1.0F}, to_world, fused);
    return {world[0], world[1], world[2]};
}

roof_triangle placed_roof::triangle(std::size_t ordinal) const noexcept {
    const auto corners = mesh->triangle(ordinal);
    return {place(corners[0]), place(corners[1]), place(corners[2])};
}

float window_edge(const fp::FpScope&, float minimum, float cell_metres, std::int32_t offset) noexcept {
    const auto on_lattice = [&](double index) { return static_cast<float>(index * static_cast<double>(cell_metres)); };
    const double index = std::nearbyint(static_cast<double>(minimum) / static_cast<double>(cell_metres));
    // A window off the lattice keeps its own minimum.
    return on_lattice(index) == minimum
               ? on_lattice(index + offset)
               : static_cast<float>(static_cast<double>(minimum) + offset * static_cast<double>(cell_metres));
}

interior_raster_counts raster_interiors(const fp::FpScope& scope, const interior_window& window,
                                        const interior_encoding& encoding, std::span<const interior_room> rooms,
                                        std::span<const std::uint32_t> room_roofs, std::span<const placed_roof> roofs,
                                        std::span<std::uint8_t> texels) {
    const axis across(scope, window.min_x, window);
    const axis along(scope, window.min_z, window);
    std::size_t widest = 0;
    for (const auto& room : rooms) {
        std::size_t triangles = 0;
        for (const auto roof : room_roofs.subspan(room.first_roof, room.roof_count))
            triangles += roofs[roof].triangle_count();
        widest = std::max(widest, triangles);
    }
    std::vector<ranged_triangle> reaching;
    reaching.reserve(widest);
    std::vector<float> samples(std::size_t{slice_cells} * slice_cells);
    composer field(encoding, window, texels);
    std::ranges::fill(texels, std::uint8_t{0});

    for (const auto& room : rooms) {
        if (room.ceiling_y == room.floor_y && room.roof_count == 0)
            continue;
        const auto columns = across.covered({room.west_x, room.east_x});
        const auto rows = along.covered({room.north_z, room.south_z});
        const cell_range covered{columns.first, columns.end, rows.first, rows.end};
        if (covered.empty())
            continue;
        field.take(room);
        // Each triangle visits only the cells that its own bounds reach.
        reaching.clear();
        for (const auto roof : room_roofs.subspan(room.first_roof, room.roof_count))
            for (std::size_t i = 0; i < roofs[roof].triangle_count(); ++i) {
                const auto corners = roofs[roof].triangle(i);
                const auto [left, right] = std::minmax({corners[0][0], corners[1][0], corners[2][0]});
                const auto [near, far] = std::minmax({corners[0][2], corners[1][2], corners[2][2]});
                const auto xs = across.reached({left, right});
                const auto zs = along.reached({near, far});
                if (const auto cells = cell_range{xs.first, xs.end, zs.first, zs.end}.within(covered); !cells.empty())
                    reaching.push_back({cells, corners});
            }
        for (std::int32_t first_z = covered.z0; first_z < covered.z1; first_z += slice_cells)
            for (std::int32_t first_x = covered.x0; first_x < covered.x1; first_x += slice_cells) {
                const cell_range slice =
                    cell_range{first_x, first_x + slice_cells, first_z, first_z + slice_cells}.within(covered);
                const auto width = slice.x1 - slice.x0;
                const auto at = [&](std::int32_t x, std::int32_t z) -> float& {
                    return samples[static_cast<std::size_t>((z - slice.z0) * width + x - slice.x0)];
                };
                std::ranges::fill(samples, unroofed);
                for (const auto& triangle : reaching) {
                    const auto cells = triangle.cells.within(slice);
                    for (std::int32_t z = cells.z0; z < cells.z1; ++z)
                        for (std::int32_t x = cells.x0; x < cells.x1; ++x)
                            at(x, z) = std::min(at(x, z), lowest_over(triangle.corners, across.edge(x), along.edge(z),
                                                                      across.edge(x + 1), along.edge(z + 1)));
                }
                for (std::int32_t z = slice.z0; z < slice.z1; ++z)
                    for (std::int32_t x = slice.x0; x < slice.x1; ++x)
                        field.add({x, z}, at(x, z));
            }
    }
    return field.counts();
}

} // namespace khaoz::render::producers
