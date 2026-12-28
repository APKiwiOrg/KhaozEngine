#include "surface_manifest_overlap.hpp"

#include <algorithm>
#include <limits>

namespace khaoz::worlddata::map::surface_detail {
namespace {

constexpr auto no_cover = std::numeric_limits<std::int64_t>::max();

// A reverse sweep assigns each elementary X interval the smallest MinZ seen so far.
class x_sweep {
  public:
    explicit x_sweep(std::span<const ordered_page_rect> pages) {
        ends_.reserve(pages.size() * 2);
        for (const auto& page : pages) {
            ends_.push_back(page.covers.min_x);
            ends_.push_back(page.covers.max_x);
        }
        std::ranges::sort(ends_);
        const auto duplicates = std::ranges::unique(ends_);
        ends_.erase(duplicates.begin(), duplicates.end());
        tree_.resize(4 * (ends_.size() - 1));
    }

    [[nodiscard]] bool add(surface_slot_rect box) {
        const auto lo = x_index(box.min_x);
        const auto hi = x_index(box.max_x);
        return update(1, 0, ends_.size() - 1, lo, hi, box.min_z) < box.max_z;
    }

  private:
    struct interval {
        std::int64_t min_z = no_cover;
        bool uniform = true;
    };

    [[nodiscard]] std::size_t x_index(std::int64_t x) const {
        return static_cast<std::size_t>(std::ranges::lower_bound(ends_, x) - ends_.begin());
    }

    std::int64_t update(std::size_t i, std::size_t first, std::size_t last, std::size_t lo, std::size_t hi,
                        std::int64_t z) {
        if (hi <= first || last <= lo)
            return no_cover;
        auto& segment = tree_[i];
        if (lo <= first && last <= hi) {
            const auto previous = segment.min_z;
            segment = {z, true};
            return previous;
        }
        const auto mid = first + (last - first) / 2;
        if (segment.uniform) {
            tree_[i * 2] = segment;
            tree_[i * 2 + 1] = segment;
        }
        const auto left = update(i * 2, first, mid, lo, hi, z);
        const auto right = update(i * 2 + 1, mid, last, lo, hi, z);
        segment = {std::min(tree_[i * 2].min_z, tree_[i * 2 + 1].min_z), false};
        return std::min(left, right);
    }

    std::vector<std::int64_t> ends_;
    std::vector<interval> tree_;
};

} // namespace

std::optional<refusal> first_directory_overlap(std::string_view surface, std::span<const ordered_page_rect> ordered) {
    if (ordered.size() < 2)
        return {};
    x_sweep sweep(ordered);
    auto first = ordered.size();
    for (auto i = ordered.size(); i != 0; --i) {
        if (sweep.add(ordered[i - 1].covers))
            first = i - 1;
    }
    if (first == ordered.size())
        return {};
    const auto tail = ordered.subspan(first + 1);
    const auto other =
        std::ranges::find_if(tail, [&](const auto& page) { return ordered[first].covers.overlaps(page.covers); });
    return refusal(refusal_reason::storage_directory_pages_overlap)
        .field_path("surfaceStorage")
        .surface_id(surface)
        .index(ordered[first].manifest_index)
        .other_index(other->manifest_index);
}

} // namespace khaoz::worlddata::map::surface_detail
