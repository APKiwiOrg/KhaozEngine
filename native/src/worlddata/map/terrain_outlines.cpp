#include "terrain_outlines.hpp"

#include "map_text.hpp"
#include "space_geometry.hpp"
#include "terrain_byte_sizes.hpp"
#include "terrain_line.hpp"
#include "terrain_sheets.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <map>
#include <span>
#include <tuple>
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

namespace charge = terrain_byte_sizes;

struct group_partition {
    std::size_t group;
    std::size_t ordinal;
    const terrain_coverage_view* partition;
};

using events = std::pmr::map<exact_value, edge_event>;
using outlines_by_line = std::pmr::map<terrain_line, std::size_t, terrain_line_less>;

template <typename Tree, typename Key>
auto admit_entry(Tree& tree, const Key& key, std::uint64_t value, scene_acquisition_admission::workspace& admission) {
    using mapped = typename Tree::mapped_type;
    const auto at = tree.lower_bound(key);
    if (at != tree.end() && !tree.key_comp()(key, at->first))
        return std::pair{at, false};
    admission.reserve(value + charge::tree_links);
    return std::pair{tree.emplace_hint(at, key, mapped{}), true};
}

void gather(const terrain_coverage_view& partition, scene_acquisition_admission::workspace& admission,
            paint::arithmetic& math, outlines_by_line& lines, std::pmr::vector<events>& ordered,
            std::pmr::memory_resource& memory) {
    const auto polygon = partition.polygon;
    const auto bytes = charge::wide_xz * polygon.size();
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
        const auto line = terrain_line::through(math, from, to);
        const auto [row, added] = admit_entry(lines, line, charge::supporting_line + charge::reference, admission);
        if (added) {
            row->second = ordered.size();
            admission.reserve(charge::feather_event + charge::tree_links);
            ordered.emplace_back();
        }
        auto& changes = ordered[row->second];
        const auto add = [&](exact_point point, std::int32_t delta) {
            auto& event = admit_entry(changes, line.coordinate(point), charge::feather_event, admission).first->second;
            event.point = horizontal(point);
            event.overlay += partition.paint.overlay_covers ? delta : 0;
            event.coverage += delta;
        };
        add(from, 1);
        add(to, -1);
    }
    admission.release(bytes);
}

template <typename Edge> void sweep(std::span<const events> lines, Edge emit) {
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
                emit(terrain_outline_edge{from, change.point});
        }
        if (overlay != 0 || coverage != 0)
            reject(refusal(refusal_reason::surface_paint_boundary_invalid)
                       .operation("Terrain.Feather")
                       .field_path(overlay != 0 ? "Overlay" : "Coverage")
                       .actual_integer(overlay != 0 ? overlay : coverage));
    }
}

} // namespace

terrain_outlines build_terrain_outlines(const fp::FpScope& scope, const map_effective_view& view,
                                        std::span<const terrain_coverage_view> partitions,
                                        scene_acquisition_admission::workspace& admission,
                                        std::pmr::memory_resource& memory) {
    terrain_outlines result{std::pmr::vector<terrain_outline>(&memory),
                            std::pmr::vector<terrain_outline_binding>(&memory)};
    if (std::ranges::none_of(partitions, [](const auto& row) { return terrain_needs_feather(row.paint); }))
        return result;

    auto workspace = admission.subscope();
    const auto sheets = connect_terrain_sheets(scope, view, partitions, workspace, memory);
    constexpr std::uint64_t group_row = 3U * charge::reference;
    constexpr std::uint64_t group_key = 64;
    static_assert(sizeof(group_partition) <= group_row);
    static_assert(sizeof(terrain_outline_key) <= group_key);
    static_assert(sizeof(outlines_by_line::value_type) <= charge::supporting_line + charge::reference);
    static_assert(sizeof(events::value_type) <= charge::feather_event);
    static_assert(!membership_byte_sizes::release_container_layout || sizeof(events) <= 64);
    static_assert(sizeof(terrain_outline_edge) <= charge::outline_edge);
    static_assert(sizeof(terrain_outline_binding) <= charge::outline_binding);
    workspace.reserve(partitions.size() * (group_row + 1U) + group_key + charge::reference + charge::tree_links);
    std::pmr::map<terrain_outline_key, std::size_t> groups(&memory);
    std::pmr::vector<group_partition> ordered(&memory);
    std::pmr::vector<std::uint8_t> feather(&memory);
    ordered.reserve(partitions.size());
    feather.reserve(partitions.size());
    for (const auto& partition : partitions) {
        if (partition.paint.overlay != 0 && !partition.paint.overlay_covers)
            continue;
        auto key = terrain_feather_key(partition);
        key.sheet = sheets.representative(key.sheet);
        const auto [row, added] = admit_entry(groups, key, group_key + charge::reference, workspace);
        if (added) {
            row->second = feather.size();
            feather.push_back(0);
        }
        const auto index = row->second;
        ordered.push_back({index, ordered.size(), &partition});
        if (terrain_needs_feather(partition.paint))
            feather[index] = 1;
    }

    std::ranges::sort(ordered, [](const auto& a, const auto& b) {
        return std::tie(a.group, a.ordinal) < std::tie(b.group, b.ordinal);
    });
    const auto outline_count = static_cast<std::size_t>(std::ranges::count(feather, std::uint8_t{1}));
    admission.reserve(outline_count * charge::vector);
    workspace.reserve(group_key + charge::reference + charge::tree_links);
    result.edges.reserve(outline_count);
    std::pmr::map<terrain_outline_key, std::size_t> bound(&memory);
    for (std::size_t group = 0; group < feather.size(); ++group) {
        if (feather[group] == 0)
            continue;
        const auto outlines = std::ranges::equal_range(ordered, group, {}, &group_partition::group);
        {
            auto scratch = workspace.subscope();
            std::size_t line_count = 0;
            for (const auto& item : outlines)
                line_count += item.partition->polygon.size();
            scratch.reserve(line_count * 64U + charge::supporting_line + charge::reference + charge::tree_links);
            paint::arithmetic math(memory, &scratch);
            outlines_by_line lines(terrain_line_less{math}, &memory);
            std::pmr::vector<events> ordered_events(&memory);
            ordered_events.reserve(line_count);
            for (const auto& item : outlines)
                gather(*item.partition, scratch, math, lines, ordered_events, memory);
            std::size_t edge_count = 0;
            sweep(ordered_events, [&](auto) { ++edge_count; });
            const auto bytes = edge_count * charge::outline_edge;
            admission.reserve(bytes);
            auto& outline = result.edges.emplace_back();
            outline.reserve(edge_count);
            sweep(ordered_events, [&](auto edge) { outline.push_back(edge); });
        }
        const auto index = result.edges.size() - 1;
        for (const auto& item : outlines) {
            if (!terrain_needs_feather(item.partition->paint))
                continue;
            const auto key = terrain_feather_key(*item.partition);
            const auto [row, added] = admit_entry(bound, key, group_key + charge::reference, workspace);
            if (added)
                row->second = index;
        }
    }
    admission.reserve(bound.size() * charge::outline_binding);
    result.bindings.reserve(bound.size());
    for (const auto& [key, index] : bound)
        result.bindings.push_back({key, index});
    return result;
}

} // namespace khaoz::worlddata::map
