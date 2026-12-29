#include "terrain_feather_index.hpp"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <ranges>

namespace khaoz::worlddata::map {
namespace {

constexpr double coordinate_limit = static_cast<double>(std::uint64_t{1} << 40U);
constexpr double reach = .25;

struct cell_bounds {
    std::int64_t min_x;
    std::int64_t max_x;
    std::int64_t min_z;
    std::int64_t max_z;
};

bool indexable(double coordinate) noexcept { return std::abs(coordinate) <= coordinate_limit; }

std::int64_t cell(double coordinate) noexcept { return static_cast<std::int64_t>(std::floor(coordinate)); }

std::optional<cell_bounds> bounds(const fp::FpScope& scope, const terrain_outline_edge& edge) noexcept {
    const auto p = wide_xz::from(edge.a), q = wide_xz::from(edge.b);
    const auto ax = p.x.to_double(scope), az = p.z.to_double(scope);
    const auto bx = q.x.to_double(scope), bz = q.z.to_double(scope);
    if (!indexable(ax) || !indexable(az) || !indexable(bx) || !indexable(bz))
        return std::nullopt;
    return cell_bounds{cell(std::min(ax, bx) - reach), cell(std::max(ax, bx) + reach), cell(std::min(az, bz) - reach),
                       cell(std::max(az, bz) + reach)};
}

} // namespace

std::optional<terrain_feather_index> terrain_feather_index::create(const fp::FpScope& scope,
                                                                   std::span<const terrain_outline_edge> edges,
                                                                   std::uint64_t available,
                                                                   std::pmr::memory_resource& memory,
                                                                   scene_acquisition_admission::workspace* admission) {
    if (edges.size() <= 4)
        return std::nullopt;
    constexpr auto max_entries = static_cast<std::uint64_t>(std::numeric_limits<std::uint32_t>::max());
    const auto capacity = std::min(available / terrain_byte_sizes::feather_cell, max_entries);
    if (capacity < edges.size())
        return std::nullopt;
    std::uint64_t count = 0;
    for (const auto& edge : edges) {
        const auto limits = bounds(scope, edge);
        if (!limits)
            return std::nullopt;
        const auto width = static_cast<std::uint64_t>(limits->max_x - limits->min_x + 1);
        const auto depth = static_cast<std::uint64_t>(limits->max_z - limits->min_z + 1);
        if (width > (capacity - count) / depth)
            return std::nullopt;
        count += width * depth;
    }
    static_assert(sizeof(terrain_feather_cell) <= terrain_byte_sizes::feather_cell);
    if (admission != nullptr)
        admission->reserve(count * terrain_byte_sizes::feather_cell);
    terrain_feather_index result(memory);
    result.entries_.reserve(static_cast<std::size_t>(count));
    for (std::size_t i = 0; i < edges.size(); ++i) {
        const auto limits = bounds(scope, edges[i]);
        if (!limits)
            return std::nullopt;
        for (auto x = limits->min_x; x <= limits->max_x; ++x)
            for (auto z = limits->min_z; z <= limits->max_z; ++z)
                result.entries_.push_back({x, z, static_cast<std::uint32_t>(i)});
    }
    std::ranges::sort(result.entries_);
    return result;
}

std::optional<std::span<const terrain_feather_cell>> terrain_feather_index::candidates(const fp::FpScope& scope,
                                                                                       wide_xz point) const noexcept {
    const auto x = point.x.to_double(scope), z = point.z.to_double(scope);
    if (!indexable(x) || !indexable(z))
        return std::nullopt;
    const auto a = cell(x), b = cell(z);
    const auto range =
        std::ranges::equal_range(entries_, std::pair{a, b}, {}, [](auto entry) { return std::pair{entry.x, entry.z}; });
    return std::span{range.begin(), range.end()};
}

} // namespace khaoz::worlddata::map
