#include "point_caster_index.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <optional>

namespace khaoz::render {
namespace {

constexpr float cell_size = 8.0F;
constexpr float query_slack = 0.25F;
constexpr auto cell_bias = static_cast<int32_t>(1U << 20U);
using cell = std::array<int32_t, 3>;

std::optional<cell> cell_of(frame_vec3 position) noexcept {
    cell coordinates{};
    for (std::size_t axis = 0; axis < position.size(); ++axis) {
        const float scaled = std::floor(position[axis] * (1.0F / cell_size));
        if (!(scaled >= -cell_bias && scaled <= cell_bias - 1))
            return std::nullopt;
        coordinates[axis] = static_cast<int32_t>(scaled);
    }
    return coordinates;
}

uint64_t cell_key(cell coordinates) noexcept {
    const auto [x, y, z] = coordinates;
    return (static_cast<uint64_t>(x + cell_bias) << 42U) | (static_cast<uint64_t>(y + cell_bias) << 21U) |
           static_cast<uint64_t>(z + cell_bias);
}

} // namespace

bool touches_point_shell(mesh_shadow_bounds sphere, const point_shadow_shape& shape) noexcept {
    const auto from_light = sphere.center - shape.center;
    const float distance_squared = dot(from_light, from_light);
    const float reach = sphere.radius + shape.radius;
    if (distance_squared > reach * reach)
        return false;
    if (shape.near_radius > 0.0F && std::sqrt(distance_squared) + sphere.radius <= shape.near_radius)
        return false;
    if (!shape.exclusion.has_volume())
        return true;
    for (std::size_t axis = 0; axis < sphere.center.size(); ++axis)
        if (!(sphere.center[axis] - sphere.radius >= shape.exclusion.minimum[axis] &&
              sphere.center[axis] + sphere.radius <= shape.exclusion.maximum[axis]))
            return true;
    return false;
}

void point_caster_index::reset() noexcept {
    bounds_.clear();
    cells_.clear();
    oversize_.clear();
    hits_.clear();
    touch_tests_ = 0;
}

void point_caster_index::add(mesh_shadow_bounds sphere) {
    const auto index = static_cast<uint32_t>(bounds_.size());
    bounds_.push_back(sphere);
    const auto coordinates = cell_of(sphere.center);
    if (sphere.radius <= cell_size && coordinates)
        cells_.push_back({cell_key(*coordinates), index});
    else
        oversize_.push_back(index);
}

void point_caster_index::seal() {
    std::ranges::sort(cells_, {}, &entry::key);
    hits_.reserve(bounds_.size());
}

void point_caster_index::test(uint32_t index, const point_shadow_shape& shape) {
    ++touch_tests_;
    if (touches_point_shell(bounds_[index], shape))
        hits_.push_back(index);
}

std::span<const uint32_t> point_caster_index::query(const point_shadow_shape& shape) {
    hits_.clear();
    for (const auto index : oversize_)
        test(index, shape);

    const float reach = shape.radius + cell_size + query_slack;
    const frame_vec3 distance{reach, reach, reach};
    const auto lower = cell_of(shape.center - distance);
    const auto upper = cell_of(shape.center + distance);
    if (!cells_.empty()) {
        const bool scan = !(shape.radius >= 0.0F) || !lower || !upper ||
                          static_cast<uint64_t>((*upper)[0] - (*lower)[0] + 1) *
                                  static_cast<uint64_t>((*upper)[1] - (*lower)[1] + 1) >
                              cells_.size();
        if (scan) {
            for (const auto& cell_entry : cells_)
                test(cell_entry.index, shape);
        } else {
            const auto [x0, y0, z0] = *lower;
            const auto [x1, y1, z1] = *upper;
            for (int32_t x = x0; x <= x1; ++x) {
                for (int32_t y = y0; y <= y1; ++y) {
                    const auto last = cell_key({x, y, z1});
                    for (auto found = std::ranges::lower_bound(cells_, cell_key({x, y, z0}), {}, &entry::key);
                         found != cells_.end() && found->key <= last; ++found)
                        test(found->index, shape);
                }
            }
        }
    }
    std::ranges::sort(hits_);
    return hits_;
}

} // namespace khaoz::render
