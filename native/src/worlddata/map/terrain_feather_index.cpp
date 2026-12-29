#include "terrain_feather_index.hpp"

#include "refusal_error.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <ranges>
#include <string_view>

namespace khaoz::worlddata::map {
namespace {

constexpr double coordinate_limit = static_cast<double>(std::uint64_t{1} << 40U);
constexpr double reach = .25;
constexpr std::uint64_t max_fine_entries_per_edge = 32;
constexpr std::uint64_t max_entries = 0x7fffffc7U;
constexpr std::uint64_t too_dense = max_entries + 1;
constexpr std::string_view edge_budget = "MaxTerrainFeatherEdgeChecks";

struct cell_bounds {
    std::int64_t min_x;
    std::int64_t max_x;
    std::int64_t min_z;
    std::int64_t max_z;
};

bool indexable(double coordinate) noexcept { return std::abs(coordinate) <= coordinate_limit; }

std::int64_t cell(double coordinate, int scale) noexcept {
    return static_cast<std::int64_t>(std::floor(coordinate * scale));
}

struct edge_bounds {
    double min_x;
    double max_x;
    double min_z;
    double max_z;

    [[nodiscard]] cell_bounds cells(int scale) const noexcept {
        return {cell(min_x, scale), cell(max_x, scale), cell(min_z, scale), cell(max_z, scale)};
    }
};

std::optional<edge_bounds> bounds(const fp::FpScope& scope, const terrain_outline_edge& edge) noexcept {
    const auto p = wide_xz::from(edge.a), q = wide_xz::from(edge.b);
    const auto ax = p.x.to_double(scope), az = p.z.to_double(scope);
    const auto bx = q.x.to_double(scope), bz = q.z.to_double(scope);
    if (!indexable(ax) || !indexable(az) || !indexable(bx) || !indexable(bz))
        return std::nullopt;
    return edge_bounds{std::min(ax, bx) - reach, std::max(ax, bx) + reach, std::min(az, bz) - reach,
                       std::max(az, bz) + reach};
}

struct grid_level {
    int scale;
    std::uint64_t limit;
    std::uint64_t entries = 0;

    void count(const edge_bounds& edge) noexcept {
        if (entries == too_dense)
            return;
        const auto cells = edge.cells(scale);
        const auto width = static_cast<std::uint64_t>(cells.max_x - cells.min_x + 1);
        const auto depth = static_cast<std::uint64_t>(cells.max_z - cells.min_z + 1);
        entries = width > (limit - entries) / depth ? too_dense : entries + width * depth;
    }
};

} // namespace

void terrain_feather_work::charge(std::size_t edges) {
    const auto next = charged_ + edges;
    if (next > default_limit)
        reject(refusal(refusal_reason::work_capacity_exceeded)
                   .budget(edge_budget)
                   .actual_count(static_cast<std::int64_t>(next))
                   .limit(static_cast<std::int64_t>(default_limit)));
    charged_ = next;
}

std::optional<terrain_feather_index> terrain_feather_index::create(const fp::FpScope& scope,
                                                                   std::span<const terrain_outline_edge> edges,
                                                                   std::uint64_t available,
                                                                   std::pmr::memory_resource& memory,
                                                                   scene_acquisition_admission::workspace* admission) {
    if (edges.size() <= 4 || available < selection_header_bytes)
        return std::nullopt;
    const auto capacity =
        std::min((available - selection_header_bytes) / terrain_byte_sizes::feather_cell, max_entries);
    if (capacity < edges.size())
        return std::nullopt;
    const auto fine_limit = std::min(max_entries, max_fine_entries_per_edge * edges.size());
    std::array grids{grid_level{8, fine_limit}, grid_level{4, fine_limit}, grid_level{2, fine_limit},
                     grid_level{1, capacity}};
    for (const auto& edge : edges) {
        const auto limits = bounds(scope, edge);
        if (!limits)
            return std::nullopt;
        for (auto& grid : grids)
            grid.count(*limits);
        if (grids.back().entries == too_dense)
            return std::nullopt;
    }
    const auto selected =
        std::ranges::find_if(grids, [capacity](const auto& grid) { return grid.entries <= capacity; });
    const auto scale = selected->scale;
    const auto count = selected->entries;
    static_assert(sizeof(terrain_feather_cell) <= terrain_byte_sizes::feather_cell);
    if (admission != nullptr)
        admission->reserve(count * terrain_byte_sizes::feather_cell);
    terrain_feather_index result(memory, scale);
    result.entries_.reserve(static_cast<std::size_t>(count));
    for (std::size_t i = 0; i < edges.size(); ++i) {
        const auto limits = bounds(scope, edges[i]);
        if (!limits)
            return std::nullopt;
        const auto cells = limits->cells(scale);
        for (auto x = cells.min_x; x <= cells.max_x; ++x)
            for (auto z = cells.min_z; z <= cells.max_z; ++z)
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
    const auto a = cell(x, cells_per_metre_), b = cell(z, cells_per_metre_);
    const auto range =
        std::ranges::equal_range(entries_, std::pair{a, b}, {}, [](auto entry) { return std::pair{entry.x, entry.z}; });
    return std::span{range.begin(), range.end()};
}

std::optional<terrain_feather_index>
terrain_feather_workspace::select(const fp::FpScope& scope, std::span<const terrain_outline_edge> edges,
                                  std::uint64_t available, std::pmr::memory_resource& memory,
                                  scene_acquisition_admission::workspace* admission) {
    const auto remaining = available - std::min(available, headers_);
    auto result = terrain_feather_index::create(scope, edges, remaining, memory, admission);
    if (result)
        headers_ += terrain_feather_index::selection_header_bytes;
    return result;
}

} // namespace khaoz::worlddata::map
