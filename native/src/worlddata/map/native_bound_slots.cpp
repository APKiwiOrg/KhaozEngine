#include "native_bound_slots.hpp"

#include "answer_errors.hpp"
#include "int128.hpp"
#include "refusal_error.hpp"
#include "surface_ranges.hpp"

#include <algorithm>
#include <bit>
#include <limits>
#include <numeric>
#include <tuple>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

lattice_cell point(patch_key_view key) noexcept { return {key.slot_x, key.slot_z}; }

bool row_order(lattice_cell a, lattice_cell b) noexcept { return std::tie(a.z, a.x) < std::tie(b.z, b.x); }

/// Sort each power-of-two Z block by X so a rectangle count needs only rank queries.
class sorted_slots {
  public:
    explicit sorted_slots(std::vector<lattice_cell> points) : points_(std::move(points)) {
        auto& first = levels_.emplace_back();
        first.reserve(points_.size());
        for (const auto p : points_)
            first.push_back(p.x);
        for (std::size_t width = 1; width < points_.size(); width *= 2) {
            const auto& previous = levels_.back();
            std::vector<std::int64_t> next;
            next.reserve(points_.size());
            for (std::size_t start = 0; start < points_.size(); start += 2 * width) {
                const auto pair = std::span(previous).subspan(start, 2 * width);
                std::ranges::merge(pair.first(width), pair.last(width), std::back_inserter(next));
            }
            levels_.push_back(std::move(next));
        }
    }

    [[nodiscard]] const auto& points() const noexcept { return points_; }

    [[nodiscard]] std::uint64_t count(surface_slot_rect rect) const noexcept {
        const auto index = [&](std::int64_t z) {
            return static_cast<std::size_t>(std::ranges::lower_bound(points_, z, {}, &lattice_cell::z) -
                                            points_.begin());
        };
        auto first = index(rect.min_z);
        const auto last = index(rect.max_z);
        std::uint64_t total = 0;
        while (first < last) {
            const auto level = std::min(std::countr_zero(first), static_cast<int>(std::bit_width(last - first) - 1));
            const auto width = std::size_t{1} << static_cast<unsigned>(level);
            const auto xs = std::span(levels_[static_cast<std::size_t>(level)]).subspan(first, width);
            total += static_cast<std::uint64_t>(std::ranges::lower_bound(xs, rect.max_x) -
                                                std::ranges::lower_bound(xs, rect.min_x));
            first += width;
        }
        return total;
    }

  private:
    std::vector<lattice_cell> points_;
    std::vector<std::vector<std::int64_t>> levels_;
};

class bound_slot_index {
  public:
    void add(lattice_cell value) {
        std::vector<lattice_cell> points{value};
        std::size_t level = 0;
        while (level < levels_.size()) {
            auto& block = levels_[level];
            if (!block)
                break;
            const auto& previous = block->points();
            std::vector<lattice_cell> next;
            next.reserve(previous.size() * 2);
            std::ranges::merge(previous, points, std::back_inserter(next), row_order);
            block.reset();
            points = std::move(next);
            ++level;
        }
        if (level == levels_.size())
            levels_.emplace_back();
        levels_[level].emplace(std::move(points));
    }

    [[nodiscard]] std::uint64_t count(surface_slot_rect rect) const noexcept {
        std::uint64_t total = 0;
        for (const auto& level : levels_)
            if (level)
                total += level->count(rect);
        return total;
    }

  private:
    std::vector<std::optional<sorted_slots>> levels_;
};

std::uint64_t area(surface_slot_rect rect) {
    const auto x = static_cast<std::uint64_t>(rect.max_x) - static_cast<std::uint64_t>(rect.min_x);
    const auto z = static_cast<std::uint64_t>(rect.max_z) - static_cast<std::uint64_t>(rect.min_z);
    constexpr auto largest = static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max());
    if (x > largest || z > largest || (x != 0 && z > largest / x))
        reject(refusal(reason::work_capacity_exceeded));
    return x * z;
}

using slot_indexes = std::map<std::string_view, bound_slot_index, ordinal_less>;

void append_uncovered(const bound_slot_index& index, const space_empty_range& range,
                      std::vector<patch_key_view>& pending) {
    std::vector<surface_slot_rect> stack{range.slots};
    while (!stack.empty()) {
        const auto rect = stack.back();
        stack.pop_back();
        const auto covered = index.count(rect);
        if (covered == area(rect))
            continue;
        if (covered == 0) {
            for (auto z = rect.min_z; z < rect.max_z; ++z)
                for (auto x = rect.min_x; x < rect.max_x; ++x)
                    pending.push_back({range.surface_id, x, z});
        } else if (rect.max_z - rect.min_z > 1) {
            const auto middle = std::midpoint(rect.min_z, rect.max_z);
            stack.push_back({rect.min_x, middle, rect.max_x, rect.max_z});
            stack.push_back({rect.min_x, rect.min_z, rect.max_x, middle});
        } else {
            const auto middle = std::midpoint(rect.min_x, rect.max_x);
            stack.push_back({middle, rect.min_z, rect.max_x, rect.max_z});
            stack.push_back({rect.min_x, rect.min_z, middle, rect.max_z});
        }
    }
}

class bound_inventory {
  public:
    explicit bound_inventory(const acquisition_keys& reserved, std::int32_t allowance)
        : limit_(static_cast<std::uint64_t>(allowance)), used_(reserved.size()) {
        for (const auto key : reserved)
            indexes_[key.surface_id].add(point(key));
    }

    void add(const space_empty_range& range) {
        const auto gross = area(range.slots);
        auto& index = indexes_[range.surface_id];
        const auto fresh = gross - index.count(range.slots);
        const auto requested = used_ + fresh;
        if (requested > limit_) {
            refusal error(reason::work_capacity_exceeded);
            error.budget("MaxCandidatePatches").limit(static_cast<std::int64_t>(limit_));
            if (requested <= static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max()))
                error.actual_count(static_cast<std::int64_t>(requested));
            else
                error.actual_text(std::string_view(std::to_string(requested)));
            reject(error);
        }
        if (fresh == 0)
            return;
        const auto first = pending.size();
        append_uncovered(index, range, pending);
        for (const auto key : std::span(pending).subspan(first))
            index.add(point(key));
        used_ = requested;
    }

    std::vector<patch_key_view> pending;

  private:
    slot_indexes indexes_;
    std::uint64_t limit_;
    std::uint64_t used_;
};

template <typename T> T value_of(lattice_result<T> result) {
    if (const auto* error = std::get_if<refusal>(&result))
        reject(*error);
    if (const auto* exact = std::get_if<exact_status>(&result))
        require(*exact);
    return std::get<T>(std::move(result));
}

void collect_bound(const bound_ref& bound, std::string_view path, std::string_view id,
                   const std::array<exact_xz, 2>& corners, const bound_surface_lookup& surface,
                   bound_inventory& inventory) {
    if (bound.kind != bound_kind::support_floor && bound.kind != bound_kind::ceiling &&
        bound.kind != bound_kind::legacy_exterior_v1)
        return;
    if (!bound.surface_id || blank(*bound.surface_id)) {
        refusal detail(reason::schema_value_required);
        detail.record_id(id).field_path(path);
        if (bound.surface_id)
            detail.surface_id(*bound.surface_id);
        reject(detail);
    }
    const auto& target = surface(*bound.surface_id).ground;
    const auto cells = value_of(cell_range(target.frame, corners.front(), corners.back()));
    inventory.add({target.id, slots_of({cells.min_x, cells.min_z, cells.max_x, cells.max_z})});
}

bool representable_slot(std::int64_t slot, exact_value unit) noexcept {
    const auto extent = product(magnitude(slot) + 1U, static_cast<std::uint64_t>(slot_cells_per_side) *
                                                          static_cast<std::uint64_t>(unit.numerator()));
    return extent <= uint128::from(static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max()));
}

int128 round_in_cells(exact_value coordinate, exact_value unit, bool up) noexcept {
    const auto numerator = signed_product(coordinate.numerator(), unit.denominator());
    const auto denominator =
        product(static_cast<std::uint64_t>(coordinate.denominator()), static_cast<std::uint64_t>(unit.numerator()));
    const auto quotient = divide(numerator.absolute(), denominator);
    const bool round_away = static_cast<bool>(quotient.remainder) && up != numerator.negative();
    const auto rounded = int128{quotient.quotient} + int128{round_away ? 1 : 0};
    return numerator.negative() ? -rounded : rounded;
}

std::pair<std::int64_t, std::int64_t> near_axis(exact_value minimum, exact_value maximum, exact_value unit,
                                                std::int64_t slot, bool reversed) noexcept {
    auto first = round_in_cells(minimum, unit, true) - int128{1};
    auto last = round_in_cells(maximum, unit, false);
    if (reversed) {
        const auto flipped_first = -last - int128{1};
        last = -first - int128{1};
        first = flipped_first;
    }
    const auto origin = signed_product(slot, slot_cells_per_side);
    return {low_int64(std::clamp(first - origin, int128{0}, int128{slot_cells_per_side})),
            low_int64(std::clamp(last - origin, int128{-1}, int128{slot_cells_per_side - 1}))};
}

std::optional<lattice_rect> near_cells(const ground_frame& frame, patch_key_view lattice,
                                       const membership_rect& window) noexcept {
    exact_value unit{};
    const auto ratio = frame.lattice.cell_unit_metres;
    if (check_frame(frame) || blank(lattice.surface_id) ||
        exact_value::make(ratio.numerator, ratio.denominator, unit) != exact_status::ok ||
        !representable_slot(lattice.slot_x, unit) || !representable_slot(lattice.slot_z, unit))
        return std::nullopt;

    const auto [min_x, max_x] = near_axis(window.minimum.x, window.maximum.x, unit, lattice.slot_x, false);
    const auto [min_z, max_z] = near_axis(window.minimum.z, window.maximum.z, unit, lattice.slot_z,
                                          frame.lattice.rows == row_direction::negative_z);
    return lattice_rect{min_x, min_z, max_x + 1, max_z + 1};
}

bool includes_cell(lattice_rect near, std::int32_t index) noexcept {
    const auto x = index % slot_cells_per_side;
    const auto z = index / slot_cells_per_side;
    return x >= near.min_x && x < near.max_x && z >= near.min_z && z < near.max_z;
}

bool overlaps(const membership_rect& window, const std::array<exact_xz, 2>& corners) noexcept {
    return window.minimum.x < corners.back().x && window.maximum.x > corners.front().x &&
           window.minimum.z < corners.back().z && window.maximum.z > corners.front().z;
}

} // namespace

std::vector<patch_key_view> collect_native_bound_slots(const space_scope& scope, const acquisition_facts& facts,
                                                       const acquisition_keys& reserved,
                                                       const bound_surface_lookup& surface) {
    membership_rect window{};
    require(scope_rectangle(scope, window));
    if (facts.footprints().empty())
        return {};
    bound_inventory inventory(reserved, scope.limits.candidate_patches);
    for (const auto& [id, footprint] : facts.footprints()) {
        const auto& lattice = surface(footprint->lattice.surface_id).ground;
        const auto near = near_cells(lattice.frame, footprint->lattice, window);
        if (near && (near->min_x >= near->max_x || near->min_z >= near->max_z))
            continue;
        for (const auto cell : footprint->slot_cells) {
            if (near && !includes_cell(*near, cell))
                continue;
            const auto corners = value_of(cell_rect(lattice.frame, footprint->lattice, cell));
            if (!overlaps(window, corners))
                continue;
            collect_bound(footprint->lower, "Lower.SurfaceId", id, corners, surface, inventory);
            collect_bound(footprint->upper, "Upper.SurfaceId", id, corners, surface, inventory);
        }
    }
    return std::move(inventory.pending);
}

} // namespace khaoz::worlddata::map
