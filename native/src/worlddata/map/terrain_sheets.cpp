#include "terrain_sheets.hpp"

#include "space_geometry.hpp"
#include "terrain_byte_sizes.hpp"
#include "terrain_line.hpp"
#include "terrain_seam.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <numeric>
#include <ranges>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

namespace charge = terrain_byte_sizes;

std::uint64_t seam_patch_bytes(const map_effective_view& view, patch_key_view key) noexcept {
    const auto* row = view.read(key);
    if (row == nullptr || row->status != surface_patch_status::present || row->payload == nullptr)
        return charge::seam_vertex + charge::tree_links;
    return terrain_boundary_bytes(row->payload->data());
}

struct interval {
    terrain_line line;
    exact_value start;
    exact_value end;
    std::size_t sheet;
};

static_assert(sizeof(interval) <= charge::supporting_line + charge::sheet_interval);
static_assert(sizeof(terrain_sheet) <= charge::sheet);

struct active_interval {
    std::size_t line = 0;
    std::size_t sheet = 0;
    exact_value end;

    [[nodiscard]] bool reaches(std::size_t current_line, exact_value start) const noexcept {
        return line == current_line && end > start;
    }
};

std::size_t root(std::span<std::size_t> roots, std::size_t node) noexcept {
    while (roots[node] != node) {
        roots[node] = roots[roots[node]];
        node = roots[node];
    }
    return node;
}

void join(std::span<std::size_t> roots, std::size_t first, std::size_t second) noexcept {
    const auto a = root(roots, first), b = root(roots, second);
    roots[std::max(a, b)] = std::min(a, b);
}

} // namespace

terrain_sheet terrain_sheets::representative(terrain_sheet sheet) const noexcept {
    const auto found = std::ranges::lower_bound(nodes, sheet);
    return nodes[roots[static_cast<std::size_t>(found - nodes.begin())]];
}

terrain_sheets connect_terrain_sheets(const fp::FpScope& scope, const map_effective_view& view,
                                      std::span<const terrain_coverage_view> partitions,
                                      scene_acquisition_admission::workspace& admission,
                                      std::pmr::memory_resource& memory) {
    std::uint64_t edges = 0;
    for (const auto& partition : partitions)
        edges += partition.polygon.size();
    const auto present = [](const space_patch_read& read) { return read.status == surface_patch_status::present; };
    const auto patch_count = static_cast<std::size_t>(std::ranges::count_if(view.reads, present));
    const auto nodes = patch_count + partitions.size();
    admission.reserve(nodes * charge::sheet);
    terrain_sheets sheets{std::pmr::vector<terrain_sheet>(&memory), std::pmr::vector<std::size_t>(&memory)};
    sheets.nodes.reserve(patch_count + partitions.size());
    for (const auto& read : view.reads)
        if (present(read))
            sheets.nodes.push_back({read.key.surface_id, read.key});
    for (const auto& partition : partitions)
        sheets.nodes.push_back(partition.sheet());
    std::ranges::sort(sheets.nodes);
    const auto duplicates = std::ranges::unique(sheets.nodes);
    sheets.nodes.erase(duplicates.begin(), duplicates.end());
    admission.reserve(sheets.nodes.size() * charge::reference);
    sheets.roots.resize(sheets.nodes.size());
    std::iota(sheets.roots.begin(), sheets.roots.end(), std::size_t{0});
    const auto find = [&](terrain_sheet sheet) -> std::optional<std::size_t> {
        const auto row = std::ranges::lower_bound(sheets.nodes, sheet);
        if (row == sheets.nodes.end() || *row != sheet)
            return std::nullopt;
        return static_cast<std::size_t>(row - sheets.nodes.begin());
    };

    auto scratch = admission.subscope();
    paint::arithmetic math(memory, &scratch);
    scratch.reserve(edges * (charge::supporting_line + charge::sheet_interval));
    std::pmr::vector<interval> lines(&memory);
    lines.reserve(static_cast<std::size_t>(edges));
    for (const auto& partition : partitions) {
        const auto sheet =
            static_cast<std::size_t>(std::ranges::lower_bound(sheets.nodes, partition.sheet()) - sheets.nodes.begin());
        for (std::size_t i = 0; i < partition.polygon.size(); ++i) {
            const auto first = partition.polygon[i], last = partition.polygon[(i + 1) % partition.polygon.size()];
            if (horizontal(first) == horizontal(last))
                continue;
            const auto line = terrain_line::through(math, first, last);
            const auto a = line.coordinate(first), b = line.coordinate(last);
            lines.push_back({line, std::min(a, b), std::max(a, b), sheet});
        }
    }

    using neighbours = std::pair<std::size_t, std::size_t>;
    static_assert(sizeof(neighbours) <= 2 * charge::reference);
    scratch.reserve(4U * view.records.size() * charge::reference);
    std::pmr::vector<neighbours> authorized(&memory);
    authorized.reserve(2U * view.records.size());
    for (const auto& witnessed : view.records) {
        const auto found = view.record(witnessed.reference);
        const auto* seam = found.record == nullptr ? nullptr : std::get_if<surface_seam>(&found.record->value);
        if (seam == nullptr)
            continue;
        const auto first = find({seam->first.patch.surface_id, seam->first.patch});
        const auto second = find({seam->second.patch.surface_id, seam->second.patch});
        const auto* left = view.surface(seam->first.patch.surface_id);
        const auto* right = view.surface(seam->second.patch.surface_id);
        if (!first || !second || left == nullptr || right == nullptr || left->ground.role != right->ground.role)
            continue;
        const auto bytes =
            2U * (seam_patch_bytes(view, seam->first.patch) + seam_patch_bytes(view, seam->second.patch)) +
            (seam->pairs.size() + 1U) * 2U * (charge::seam_address + charge::tree_links);
        scratch.reserve(bytes);
        const bool valid = validate_terrain_seam(scope, view, found.record->id, *seam, memory);
        scratch.release(bytes);
        if (valid && *first != *second) {
            authorized.emplace_back(*first, *second);
            authorized.emplace_back(*second, *first);
        }
    }

    std::ranges::sort(authorized);
    authorized.erase(std::ranges::unique(authorized).begin(), authorized.end());
    terrain_line_less before{math};
    std::ranges::sort(lines, [&](const auto& a, const auto& b) {
        if (before(a.line, b.line))
            return true;
        if (before(b.line, a.line))
            return false;
        return a.start < b.start;
    });
    static_assert(sizeof(active_interval) <= charge::active_interval);
    scratch.reserve(sheets.nodes.size() * (charge::reference + 2U * charge::active_interval));
    std::pmr::vector<std::size_t> owner(sheets.nodes.size(), &memory);
    for (std::size_t i = 0; i < owner.size(); ++i)
        owner[i] = i > 0 && sheets.nodes[i - 1].owner == sheets.nodes[i].owner ? owner[i - 1] : i;
    std::pmr::vector<active_interval> recent_sheet(sheets.nodes.size(), &memory);
    std::pmr::vector<active_interval> recent_owner(sheets.nodes.size(), &memory);
    std::size_t line_id = 0;
    const terrain_line* previous = nullptr;
    for (const auto& next : lines) {
        if (previous == nullptr || before(*previous, next.line))
            ++line_id;
        previous = &next.line;
        auto& group = recent_owner[owner[next.sheet]];
        if (group.reaches(line_id, next.start))
            join(sheets.roots, group.sheet, next.sheet);
        const auto adjacent = std::ranges::equal_range(authorized, next.sheet, {}, &neighbours::first);
        for (const auto& [source, connected] : adjacent)
            if (recent_sheet[connected].reaches(line_id, next.start))
                join(sheets.roots, connected, next.sheet);
        auto& same = recent_sheet[next.sheet];
        if (same.line != line_id || same.end < next.end)
            same = {line_id, next.sheet, next.end};
        if (group.line != line_id || group.end < next.end)
            group = {line_id, next.sheet, next.end};
    }
    for (std::size_t i = 0; i < sheets.roots.size(); ++i)
        sheets.roots[i] = root(sheets.roots, i);
    return sheets;
}

} // namespace khaoz::worlddata::map
