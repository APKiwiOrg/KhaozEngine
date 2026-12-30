#include "rest_height.hpp"

#include <algorithm>
#include <cmath>

namespace khaoz::worlddata::nav {
namespace {

/// The four cells around a corner that a stand is joined with there. Bit zero of a place is the column along X, bit one
/// the one along Z, both counted from the stand.
class corner_cells {
  public:
    corner_cells(const world_ground& ground, node stand, direction side) noexcept : side_(side) {
        cells_[0] = stand;
        std::array<std::size_t, 4> reached{};
        for (std::size_t next = 0, count = 1; next < count; ++next)
            for (std::size_t place = 1; place < cells_.size(); ++place) {
                if (cells_[place])
                    continue;
                cells_[place] = ground.joined(*cells_[reached[next]], step(reached[next], place));
                if (cells_[place])
                    reached[count++] = place;
            }
    }
    [[nodiscard]] const std::optional<node>& opposite() const noexcept { return cells_[3]; }
    [[nodiscard]] double mean_height(const world_ground& ground) const noexcept {
        double sum = 0.0;
        int count = 0;
        for (const auto& cell : cells_)
            if (cell) {
                sum += ground.feet(*cell).y;
                ++count;
            }
        return sum / count;
    }

  private:
    [[nodiscard]] direction step(std::size_t from, std::size_t to) const noexcept {
        const auto along = [&](std::size_t bit) {
            return static_cast<int>(to >> bit & 1u) - static_cast<int>(from >> bit & 1u);
        };
        return {along(0) * side_.x, along(1) * side_.z};
    }

    direction side_;
    std::array<std::optional<node>, 4> cells_;
};

/// Where a point lies between the centre of its cell and the border on its side: zero to one.
struct offset_from_centre {
    int32_t side;
    double part;

    offset_from_centre(float point, float centre, float cell_size) noexcept
        : side(point < centre ? -1 : 1),
          part(std::min(std::abs(static_cast<double>(point) - centre) * 2.0 / cell_size, 1.0)) {}
};

float height_between(const world_ground& ground, node stand, ground_point point) noexcept {
    const auto centre = ground.feet(stand);
    const auto cell_size = ground.world().centers().cell_size;
    const offset_from_centre x(point.x, centre.x, cell_size);
    const offset_from_centre z(point.z, centre.z, cell_size);
    const double own = centre.y;
    const auto border = [&](direction step) {
        const auto beside = ground.joined(stand, step);
        return beside ? (ground.feet(*beside).y - own) * 0.5 : 0.0;
    };
    const double to_x = x.part == 0.0 ? 0.0 : border({x.side, 0});
    const double to_z = z.part == 0.0 ? 0.0 : border({0, z.side});
    double rise = to_x * x.part + to_z * z.part;
    if (x.part != 0.0 && z.part != 0.0) {
        const double corner = corner_cells(ground, stand, {x.side, z.side}).mean_height(ground) - own;
        rise += (corner - to_x - to_z) * x.part * z.part;
    }
    // On a centre and on level ground the stored bits stay as they are.
    return rise == 0.0 ? centre.y : static_cast<float>(own + rise);
}

std::optional<node> stand_under(const world_ground& ground, node stand, direction column) noexcept {
    const direction step{column.x - stand.x, column.z - stand.z};
    if (step.x == 0 && step.z == 0)
        return stand;
    if (std::abs(step.x) > 1 || std::abs(step.z) > 1)
        return std::nullopt;
    return step.x == 0 || step.z == 0 ? ground.joined(stand, step) : corner_cells(ground, stand, step).opposite();
}

} // namespace

std::optional<rest> rest_near(const world_ground& ground, node stand, ground_point point) noexcept {
    const auto column = ground.world().column_of(point.x, point.z);
    if (!column || !ground.has(stand))
        return std::nullopt;
    const auto under = stand_under(ground, stand, *column);
    if (ground.waits() || !under)
        return std::nullopt;
    const float height = height_between(ground, *under, point);
    const float water = ground.water_height(*column);
    if (ground.waits())
        return std::nullopt;
    return rest{*under, height, water > height ? water - height : 0.0F};
}

std::optional<rest> rest_at(const world_ground& ground, khaoz_nav_vector point) noexcept {
    const auto column = ground.world().column_of(point.x, point.z);
    if (!column)
        return std::nullopt;
    return rest_near(ground, {ground.nearest_rank(point), column->x, column->z}, {point.x, point.z});
}

} // namespace khaoz::worlddata::nav
