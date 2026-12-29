#include "terrain_outlines.hpp"

#include "map_text.hpp"
#include "space_geometry.hpp"
#include "terrain_line.hpp"
#include "terrain_sheets.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <map>
#include <span>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {

std::strong_ordering terrain_sheet::operator<=>(const terrain_sheet& other) const noexcept {
    if (const auto order = ordinal_compare(owner, other.owner); order != 0)
        return order <=> 0;
    if (patch.has_value() != other.patch.has_value())
        return patch.has_value() <=> other.patch.has_value();
    return patch ? key_compare(*patch, *other.patch) <=> 0 : std::strong_ordering::equal;
}

bool terrain_needs_feather(paint_coverage paint) noexcept {
    return paint.feather && paint.overlay_covers && paint.overlay != 0 && paint.underlay != 0 &&
           paint.underlay != paint.overlay;
}

terrain_outline_key terrain_feather_key(const terrain_coverage_view& partition) noexcept {
    const auto paint = partition.paint;
    return {partition.sheet(), paint.overlay_covers && paint.overlay != 0 ? paint.overlay : paint.underlay};
}

std::optional<std::size_t> terrain_outlines::find(terrain_outline_key key) const noexcept {
    const auto found = std::ranges::lower_bound(bindings, key, {}, &terrain_outline_binding::key);
    if (found == bindings.end() || found->key != key)
        return std::nullopt;
    return found->outline;
}

namespace {

struct edge_event {
    exact_xz point;
    std::int32_t overlay;
    std::int32_t coverage;
};

struct outline_group {
    std::pmr::vector<const terrain_coverage_view*> partitions;
    bool feather = false;
};

using events = std::pmr::map<exact_value, edge_event>;
using outlines_by_line = std::pmr::map<terrain_line, std::size_t, terrain_line_less>;

void gather(const terrain_coverage_view& partition, terrain_admission& admission, paint::arithmetic& math,
            outlines_by_line& lines, std::pmr::vector<events>& ordered, std::pmr::memory_resource& memory) {
    const auto polygon = partition.polygon;
    const auto bytes = 256U + 256U * polygon.size();
    admission.reserve(bytes);
    paint::polygon work(&memory);
    work.reserve(polygon.size());
    for (const auto& point : polygon)
        work.push_back(wide_point::from(point).xz());
    const bool reverse = paint::area_sign(math, work) < 0;
    const auto point_at = [&](std::size_t index) { return polygon[reverse ? polygon.size() - index - 1 : index]; };
    for (std::size_t i = 0; i < polygon.size(); ++i) {
        const auto from = point_at(i), to = point_at((i + 1) % polygon.size());
        if (horizontal(from) == horizontal(to))
            continue;
        admission.reserve(1024);
        const auto line = terrain_line::through(math, from, to);
        const auto [row, added] = lines.try_emplace(line, ordered.size());
        if (added)
            ordered.emplace_back();
        auto& changes = ordered[row->second];
        const auto add = [&](exact_point point, std::int32_t delta) {
            auto& event = changes[line.coordinate(point)];
            event.point = horizontal(point);
            event.overlay += partition.paint.overlay_covers ? delta : 0;
            event.coverage += delta;
        };
        add(from, 1);
        add(to, -1);
    }
    admission.release(bytes);
}

terrain_outline sweep(std::span<const events> lines, std::pmr::memory_resource& memory) {
    terrain_outline edges(&memory);
    for (const auto& line : lines) {
        std::int32_t overlay = 0, coverage = 0;
        exact_xz from{};
        for (const auto& row : line) {
            const auto& change = row.second;
            const bool before = overlay != 0 && coverage != 0;
            overlay += change.overlay;
            coverage += change.coverage;
            const bool after = overlay != 0 && coverage != 0;
            if (!before && after)
                from = change.point;
            if (before && !after)
                edges.push_back({from, change.point});
        }
        if (overlay != 0 || coverage != 0)
            reject(refusal(refusal_reason::surface_paint_boundary_invalid)
                       .operation("Terrain.Feather")
                       .field_path(overlay != 0 ? "Overlay" : "Coverage")
                       .actual_integer(overlay != 0 ? overlay : coverage));
    }
    return edges;
}

std::uint64_t list_capacity(std::size_t size) noexcept {
    std::uint64_t capacity = size == 0 ? 0 : 4;
    while (capacity < size)
        capacity *= 2;
    return capacity;
}

std::uint64_t next_prime(std::uint64_t minimum) noexcept {
    // The managed dictionary's backing array determines the preparation charge.
    constexpr std::array<std::uint32_t, 72> primes{
        3,      7,       11,      17,      23,      29,      37,      47,      59,      71,      89,      107,
        131,    163,     197,     239,     293,     353,     431,     521,     631,     761,     919,     1103,
        1327,   1597,    1931,    2333,    2801,    3371,    4049,    4861,    5839,    7013,    8419,    10103,
        12143,  14591,   17519,   21023,   25229,   30293,   36353,   43627,   52361,   62851,   75431,   90523,
        108631, 130363,  156437,  187751,  225307,  270371,  324449,  389357,  467237,  560689,  672827,  807403,
        968897, 1162687, 1395263, 1674319, 2009191, 2411033, 2893249, 3471899, 4166287, 4999559, 5999471, 7199369};
    const auto known = std::ranges::lower_bound(primes, minimum);
    if (known != primes.end())
        return *known;
    for (auto candidate = minimum | 1U; candidate < std::numeric_limits<std::int32_t>::max(); candidate += 2) {
        if ((candidate - 1) % 101 == 0)
            continue;
        std::uint64_t divisor = 3;
        while (divisor * divisor <= candidate && candidate % divisor != 0)
            divisor += 2;
        if (divisor * divisor > candidate)
            return candidate;
    }
    return minimum;
}

void admit_binding(std::size_t count, std::uint64_t& capacity, terrain_admission& admission) {
    constexpr std::uint64_t entry = 80;
    if (count < capacity)
        return;
    const auto request = std::max(std::uint64_t{3}, capacity * 2);
    const auto scratch = 2 * request * entry;
    admission.reserve(scratch);
    const auto next = next_prime(request);
    admission.release(scratch + capacity * entry - next * entry);
    capacity = next;
}

} // namespace

terrain_outlines build_terrain_outlines(const fp::FpScope& scope, const map_effective_view& view,
                                        std::span<const terrain_coverage_view> partitions, terrain_admission& admission,
                                        std::pmr::memory_resource& memory) {
    terrain_outlines result{std::pmr::vector<terrain_outline>(&memory),
                            std::pmr::vector<terrain_outline_binding>(&memory)};
    if (std::ranges::none_of(partitions, [](const auto& row) { return terrain_needs_feather(row.paint); }))
        return result;

    const auto start = admission.bytes();
    admission.reserve(128U * partitions.size());
    const auto sheet_start = admission.bytes();
    const auto sheets = connect_terrain_sheets(scope, view, partitions, admission, memory);
    const auto sheet_bytes = admission.bytes() - sheet_start;
    std::pmr::map<terrain_outline_key, std::size_t> groups(&memory);
    std::pmr::vector<outline_group> ordered(&memory);
    for (const auto& partition : partitions) {
        if (partition.paint.overlay != 0 && !partition.paint.overlay_covers)
            continue;
        auto key = terrain_feather_key(partition);
        key.sheet = sheets.representative(key.sheet);
        const auto [row, added] = groups.try_emplace(key, ordered.size());
        if (added)
            ordered.push_back({std::pmr::vector<const terrain_coverage_view*>(&memory)});
        auto& group = ordered[row->second];
        group.partitions.push_back(&partition);
        group.feather = group.feather || terrain_needs_feather(partition.paint);
    }

    std::uint64_t capacity = 0, retained_edges = 0;
    std::pmr::map<terrain_outline_key, std::size_t> bound(&memory);
    for (const auto& group : ordered) {
        if (!group.feather)
            continue;
        const auto group_start = admission.bytes();
        paint::arithmetic math(memory);
        outlines_by_line lines(terrain_line_less{math}, &memory);
        std::pmr::vector<events> ordered_events(&memory);
        for (const auto* partition : group.partitions)
            gather(*partition, admission, math, lines, ordered_events, memory);
        auto outline = sweep(ordered_events, memory);
        const auto bytes = 16U + 128U * list_capacity(outline.size());
        retained_edges += bytes;
        admission.complete(group_start, bytes);
        const auto index = result.edges.size();
        result.edges.push_back(std::move(outline));
        for (const auto* partition : group.partitions) {
            if (!terrain_needs_feather(partition->paint))
                continue;
            const auto key = terrain_feather_key(*partition);
            if (bound.contains(key))
                continue;
            admit_binding(bound.size(), capacity, admission);
            bound.emplace(key, index);
        }
    }
    result.bindings.reserve(bound.size());
    for (const auto& [key, index] : bound)
        result.bindings.push_back({key, index});
    admission.release(sheet_bytes);
    admission.complete(start, capacity * 80U + retained_edges);
    return result;
}

} // namespace khaoz::worlddata::map
