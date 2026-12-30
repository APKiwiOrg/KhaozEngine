#include "bound_slot_inventory.hpp"

#include "refusal_error.hpp"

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

std::uint64_t inventory_area(surface_slot_rect rect) {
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
        if (covered == inventory_area(rect))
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

class bound_slot_state {
  public:
    bound_slot_state(const acquisition_keys& reserved, std::int32_t allowance, slot_excess excess)
        : limit_(static_cast<std::uint64_t>(allowance)), used_(reserved.size()), excess_(excess) {
        for (const auto key : reserved)
            indexes_[key.surface_id].add(point(key));
    }

    void add(const space_empty_range& range) {
        const auto gross = inventory_area(range.slots);
        auto& index = indexes_[range.surface_id];
        const auto fresh = gross - index.count(range.slots);
        const auto requested = used_ + fresh;
        if (requested > limit_) {
            refusal error(reason::work_capacity_exceeded);
            error.budget("MaxCandidatePatches").limit(static_cast<std::int64_t>(limit_));
            if (excess_ == slot_excess::first_slot)
                error.actual_count(static_cast<std::int64_t>(limit_) + 1);
            else if (requested <= static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max()))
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
    slot_excess excess_;
};

} // namespace

struct bound_slot_inventory::state {
    state(const acquisition_keys& reserved, std::int32_t limit, slot_excess excess)
        : inventory(reserved, limit, excess) {}
    bound_slot_state inventory;
};

bound_slot_inventory::bound_slot_inventory(const acquisition_keys& reserved, std::int32_t limit, slot_excess excess)
    : state_(std::make_unique<state>(reserved, limit, excess)) {}
bound_slot_inventory::~bound_slot_inventory() = default;

void bound_slot_inventory::add(const space_empty_range& range) { state_->inventory.add(range); }

std::vector<patch_key_view> bound_slot_inventory::take() { return std::move(state_->inventory.pending); }

std::uint64_t bound_slot_area(surface_slot_rect range) { return inventory_area(range); }

} // namespace khaoz::worlddata::map
