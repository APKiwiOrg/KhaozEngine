#include "point_caster_index.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <cstddef>
#include <optional>
#include <ranges>

namespace khaoz::render {
namespace {

constexpr float cell_size = 8.0F;
constexpr float query_slack = 0.25F;
constexpr std::size_t word_bits = 64;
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

uint64_t column_key(int32_t x, int32_t z) noexcept {
    return (static_cast<uint64_t>(x + cell_bias) << 21U) | static_cast<uint64_t>(z + cell_bias);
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
    added_.clear();
    cells_.clear();
    bucket_starts_.clear();
    oversize_.clear();
    hits_.clear();
    touch_tests_ = 0;
    sealed_ = false;
}

void point_caster_index::recycle_bounds(std::vector<mesh_shadow_bounds>& previous) noexcept {
    bounds_.swap(previous);
    reset();
}

void point_caster_index::add(mesh_shadow_bounds sphere) {
    bounds_.push_back(sphere);
    sealed_ = false;
}

std::size_t point_caster_index::bucket_of(uint64_t column) const noexcept {
    constexpr uint64_t golden_ratio = 0x9E3779B97F4A7C15U;
    const auto buckets = bucket_starts_.size() - 1;
    return static_cast<std::size_t>((column * golden_ratio) >> 32U) & (buckets - 1);
}

void point_caster_index::seal() {
    if (sealed_)
        return;
    added_.clear();
    oversize_.clear();
    for (uint32_t index = 0; index < size(); ++index) {
        const auto& sphere = bounds_[index];
        const auto coordinates = cell_of(sphere.center);
        if (sphere.radius <= cell_size && coordinates) {
            const auto [x, y, z] = *coordinates;
            added_.push_back({column_key(x, z), y, index});
        } else {
            oversize_.push_back(index);
        }
    }
    bucket_starts_.assign(std::bit_ceil(added_.size()) + 1, 0);
    for (const auto& item : added_)
        ++bucket_starts_[bucket_of(item.column)];
    uint32_t end = 0;
    for (auto& start : bucket_starts_)
        start = end += start;
    cells_.resize(added_.size());
    for (const auto& item : added_ | std::views::reverse)
        cells_[--bucket_starts_[bucket_of(item.column)]] = item;

    touched_.assign((bounds_.size() + word_bits - 1) / word_bits, 0);
    first_word_ = touched_.size();
    end_word_ = 0;
    hits_.reserve(bounds_.size());
    sealed_ = true;
}

void point_caster_index::test(uint32_t index, const point_shadow_shape& shape) {
    ++touch_tests_;
    if (!touches_point_shell(bounds_[index], shape))
        return;
    const std::size_t word = index / word_bits;
    touched_[word] |= uint64_t{1} << (index % word_bits);
    first_word_ = std::min(first_word_, word);
    end_word_ = std::max(end_word_, word + 1);
}

void point_caster_index::gather_hits() {
    hits_.clear();
    for (std::size_t word = first_word_; word < end_word_; ++word) {
        for (auto bits = touched_[word]; bits != 0; bits &= bits - 1)
            hits_.push_back(static_cast<uint32_t>(word * word_bits) + static_cast<uint32_t>(std::countr_zero(bits)));
        touched_[word] = 0;
    }
    first_word_ = touched_.size();
    end_word_ = 0;
}

std::span<const uint32_t> point_caster_index::query(const point_shadow_shape& shape) {
    if (!sealed_)
        seal();
    for (const auto index : oversize_)
        test(index, shape);

    const float reach = shape.radius + cell_size + query_slack;
    const frame_vec3 distance{reach, reach, reach};
    const auto lower = cell_of(shape.center - distance);
    const auto upper = cell_of(shape.center + distance);
    if (!cells_.empty()) {
        const bool scan = !(shape.radius >= 0.0F) || !lower || !upper ||
                          static_cast<uint64_t>((*upper)[0] - (*lower)[0] + 1) *
                                  static_cast<uint64_t>((*upper)[2] - (*lower)[2] + 1) >
                              cells_.size();
        if (scan) {
            for (const auto& item : cells_)
                test(item.index, shape);
        } else {
            const auto [x0, y0, z0] = *lower;
            const auto [x1, y1, z1] = *upper;
            for (int32_t x = x0; x <= x1; ++x) {
                for (int32_t z = z0; z <= z1; ++z) {
                    const auto column = column_key(x, z);
                    const auto bucket = bucket_of(column);
                    const auto start = bucket_starts_[bucket];
                    const auto count = bucket_starts_[bucket + 1] - start;
                    for (const auto& item : std::span{cells_}.subspan(start, count))
                        if (item.column == column && item.height >= y0 && item.height <= y1)
                            test(item.index, shape);
                }
            }
        }
    }
    gather_hits();
    return hits_;
}

} // namespace khaoz::render
