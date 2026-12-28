#include "paint_target_cells.hpp"

#include "bounds_stab_index.hpp"
#include "map_text.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <functional>
#include <limits>
#include <map>
#include <numeric>
#include <set>

namespace khaoz::worlddata::map::paint {

exact_value enclosing_bound(arithmetic& math, const wide_rational& value, bool ceiling) {
    exact_value result;
    if (value.try_narrow(result) == exact_status::ok)
        return result;
    auto low = std::numeric_limits<std::int64_t>::min();
    auto high = std::numeric_limits<std::int64_t>::max();
    const auto one = wide_rational::from(1);
    const auto lower = wide_rational::from(low);
    const auto upper = wide_rational::from(high);
    const auto min_order = math.compare(value, ceiling ? math.subtract(lower, one) : lower);
    const auto max_order = math.compare(value, ceiling ? upper : math.add(upper, one));
    if (min_order < 0 || (ceiling && min_order == 0) || max_order > 0 || (!ceiling && max_order == 0))
        throw precision_error{};
    while (low < high) {
        const auto mid = std::midpoint(high, low);
        if (math.compare(wide_rational::from(mid), value) <= 0)
            low = mid;
        else
            high = mid - 1;
    }
    if (ceiling && math.compare(wide_rational::from(low), value) < 0)
        ++low;
    if (exact_value::make(low, 1, result) != exact_status::ok)
        throw precision_error{};
    return result;
}

namespace {

struct read_row {
    std::int64_t slot_z;
    std::span<const space_patch_read> slots;
};

void mark_cells(cell_mask& cells, const lattice_rect& range, patch_key_view key) noexcept {
    const auto x0 = key.slot_x == floor_slot(range.min_x) ? slot_cell(range.min_x, 0) : 0;
    const auto x1 = key.slot_x == floor_slot(range.max_x - 1) ? slot_cell(range.max_x - 1, 0) + 1 : 64;
    const auto z0 = key.slot_z == floor_slot(range.min_z) ? slot_cell(0, range.min_z) / 64 : 0;
    const auto z1 = key.slot_z == floor_slot(range.max_z - 1) ? slot_cell(0, range.max_z - 1) / 64 + 1 : 64;
    const auto width = static_cast<unsigned>(x1 - x0);
    const auto span = (width == 64 ? ~std::uint64_t{0} : (std::uint64_t{1} << width) - 1) << static_cast<unsigned>(x0);
    for (auto z = z0; z < z1; ++z)
        cells.rows[static_cast<std::size_t>(z)] |= span;
}

std::span<const space_patch_read> target_reads(const effective_surface& target,
                                               std::span<const space_patch_read> reads) {
    const auto by_surface = [](const auto& read) { return read.key.surface_id; };
    const auto matching = std::ranges::equal_range(reads, target.ground.id, ordinal_less{}, by_surface);
    return {matching.begin(), matching.end()};
}

std::pmr::vector<read_row> index_rows(std::span<const space_patch_read> slots, std::pmr::memory_resource& memory) {
    std::pmr::vector<read_row> rows(&memory);
    for (std::size_t first = 0; first < slots.size();) {
        const auto z = slots[first].key.slot_z;
        auto end = first + 1;
        while (end < slots.size() && slots[end].key.slot_z == z)
            ++end;
        rows.push_back({z, slots.subspan(first, end - first)});
        first = end;
    }
    return rows;
}

} // namespace

std::optional<std::pmr::vector<target_cells>>
find_target_cells(arithmetic& math, const effective_surface& target, std::span<const source> paints,
                  std::span<const space_patch_read> reads, std::int64_t allowance, std::pmr::memory_resource& memory) {
    const auto slots = target_reads(target, reads);
    std::pmr::vector<target_cells> found(&memory);
    if (target.pose) {
        for (const auto& read : slots)
            if (read.status == surface_patch_status::present)
                found.push_back({&read, cell_mask::all()});
        return found;
    }
    const auto rows = index_rows(slots, memory);
    std::pmr::map<std::pair<std::int64_t, std::int64_t>, target_cells> hit(&memory);
    for (const auto& item : paints) {
        const auto& box = item.box;
        const auto range =
            take(cell_range(target.ground.frame,
                            {enclosing_bound(math, box.minimum.x, false), enclosing_bound(math, box.minimum.z, false)},
                            {enclosing_bound(math, box.maximum.x, true), enclosing_bound(math, box.maximum.z, true)}));
        if (range.max_x <= range.min_x || range.max_z <= range.min_z)
            continue;
        const auto max_z = floor_slot(range.max_z - 1);
        const auto max_x = floor_slot(range.max_x - 1);
        for (auto row = std::ranges::lower_bound(rows, floor_slot(range.min_z), {}, &read_row::slot_z);
             row != rows.end() && row->slot_z <= max_z; ++row) {
            const auto by_x = [](const auto& read) { return read.key.slot_x; };
            for (auto it = std::ranges::lower_bound(row->slots, floor_slot(range.min_x), {}, by_x);
                 it != row->slots.end() && it->key.slot_x <= max_x; ++it) {
                if (it->status != surface_patch_status::present)
                    continue;
                const auto key = std::pair{it->key.slot_z, it->key.slot_x};
                auto entry = hit.lower_bound(key);
                if (entry == hit.end() || entry->first != key) {
                    if (static_cast<std::int64_t>(hit.size()) >= allowance)
                        return std::nullopt;
                    entry = hit.emplace_hint(entry, key, target_cells{&*it, {}});
                }
                mark_cells(entry->second.cells, range, it->key);
            }
        }
    }
    found.reserve(hit.size());
    for (const auto& [key, row] : hit)
        found.push_back(row);
    return found;
}

std::pmr::vector<target_face> capture_targets(const fp::FpScope& scope, const effective_surface& target,
                                              std::span<const target_cells> cells, arithmetic& math,
                                              preparation_bytes& bytes, std::pmr::memory_resource& memory) {
    const auto pose = pose_of(target);
    std::pmr::vector<target_face> output(&memory);
    for (const auto& row : cells) {
        const auto start = bytes.current();
        const auto& patch = acquired(*row.read);
        const auto checked = take(validate_ground(target.ground, patch));
        bytes.before_compile(checked, row.cells, preparation_bytes::subdivisions(patch));
        const auto local = take(compile_ground(checked, {.cells = row.cells}, memory));
        const auto& unposed = local.data();
        const auto inventory = preparation_bytes::compiled(unposed);
        bytes.complete({.start = start, .retained = inventory});
        const auto transform_start = bytes.current();
        if (pose && !unposed.exact.empty())
            bytes.reserve(2U * inventory);
        const auto posed = take(transform_patch(scope, unposed, pose ? &*pose : nullptr, memory));
        if (posed)
            bytes.complete({.start = transform_start, .retained = inventory});
        const auto& shape = posed ? posed->data() : unposed;
        bytes.reserve(shape.faces.size(), 512);
        for (const auto& face : shape.faces) {
            const auto triangle = triangle_of(shape, face);
            polygon parent(&memory);
            for (const auto& point : triangle)
                parent.push_back(wide_xz::from({point.x, point.z}));
            normalize(math, parent);
            const auto box = polygon_bounds(math, parent);
            output.push_back({shape.key, face, triangle, std::move(parent), box});
        }
        bytes.complete({.start = start, .retained = 512U * shape.faces.size()});
    }
    return output;
}

std::optional<std::pmr::vector<face_pair>> candidate_pairs(arithmetic& math, std::span<const target_face> faces,
                                                           std::span<const source> sources, std::int64_t limit,
                                                           preparation_bytes& bytes,
                                                           std::pmr::memory_resource& memory) {
    std::pmr::vector<face_pair> pairs(&memory);
    if (faces.empty() || sources.empty())
        return pairs;
    const auto left = faces.size();
    const auto total = left + sources.size();
    const auto start = bytes.current();
    bytes.reserve(512U + 256U * total * std::bit_width(total));
    const auto box = [&](std::size_t i) -> const bounds& { return i < left ? faces[i].box : sources[i - left].box; };
    const auto before = [&](const wide_rational& a, const wide_rational& b) { return math.compare(a, b) < 0; };
    std::pmr::vector<wide_rational> zs(&memory);
    std::pmr::vector<std::size_t> enter(&memory), exit(&memory);
    for (std::size_t i = 0; i < total; ++i) {
        zs.push_back(box(i).minimum.z);
        zs.push_back(box(i).maximum.z);
        enter.push_back(i);
        exit.push_back(i);
    }
    std::ranges::sort(zs, before);
    zs.erase(std::unique(zs.begin(), zs.end()), zs.end());
    const auto ordered = [&](std::size_t a, std::size_t b, auto choose) {
        const auto cmp = math.compare(std::invoke(choose, box(a)).x, std::invoke(choose, box(b)).x);
        return cmp == 0 ? a < b : cmp < 0;
    };
    std::ranges::sort(enter, [&](auto a, auto b) { return ordered(a, b, &bounds::minimum); });
    std::ranges::sort(exit, [&](auto a, auto b) { return ordered(a, b, &bounds::maximum); });

    enum class state : std::uint8_t { pending, active, retired };
    std::pmr::vector<state> states(total, &memory);
    using ordered_lows = std::pmr::set<std::pair<std::size_t, std::size_t>>;
    std::array<ordered_lows, 2> lows{ordered_lows(&memory), ordered_lows(&memory)};
    std::array<ring_stab_index, 2> indexes{ring_stab_index(zs.size(), memory), ring_stab_index(zs.size(), memory)};
    std::pmr::vector<edge_span> spans(&memory);
    const auto side = [&](std::size_t i) -> std::size_t { return i < left ? 0 : 1; };
    for (std::size_t i = 0; i < total; ++i) {
        const auto low = std::ranges::lower_bound(zs, box(i).minimum.z, before);
        const auto high = std::ranges::lower_bound(zs, box(i).maximum.z, before);
        spans.push_back(indexes[side(i)].span_of(static_cast<std::size_t>(low - zs.begin()),
                                                 static_cast<std::size_t>(high - zs.begin())));
    }
    std::size_t retired = 0;
    for (const auto current : enter) {
        const auto own = side(current);
        const auto other = 1 - own;
        while (retired < total && !before(box(current).minimum.x, box(exit[retired]).maximum.x)) {
            const auto old = exit[retired++];
            if (states[old] == state::active) {
                lows[side(old)].erase({spans[old].low, old});
                indexes[side(old)].remove(spans[old], old);
            }
            states[old] = state::retired;
        }
        const auto add = [&](std::size_t candidate) {
            if (!overlaps(math, box(candidate), box(current)))
                return true;
            if (static_cast<std::int64_t>(pairs.size()) >= limit)
                return false;
            bytes.reserve(32);
            pairs.push_back(own == 0 ? face_pair{current, candidate - left} : face_pair{candidate, current - left});
            return true;
        };
        const auto span = spans[current];
        for (auto it = lows[other].lower_bound({span.low, 0}); it != lows[other].end() && it->first < span.high; ++it)
            if (!add(it->second))
                return std::nullopt;
        if (!indexes[other].at(span.low, [&](auto earlier) { return spans[earlier].low >= span.low || add(earlier); }))
            return std::nullopt;
        if (states[current] != state::retired) {
            lows[own].emplace(span.low, current);
            indexes[own].add(span, current);
            states[current] = state::active;
        }
    }
    std::ranges::sort(pairs);
    const auto capacity = pairs.empty() ? 0U : std::bit_ceil(std::max(std::size_t{4}, pairs.size()));
    bytes.complete({.start = start, .retained = 8U * capacity});
    return pairs;
}

} // namespace khaoz::worlddata::map::paint
