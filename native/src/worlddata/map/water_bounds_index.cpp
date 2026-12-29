#include "water_bounds_index.hpp"

#include "paint_clip.hpp"

#include <algorithm>
#include <limits>
#include <memory_resource>

namespace khaoz::worlddata::map {
namespace {

constexpr std::size_t leaf_bounds = 8;
constexpr auto no_child = std::numeric_limits<std::size_t>::max();

bool overlaps(paint::arithmetic& math, const water_geometry::bounds& a, const water_geometry::bounds& b) {
    return paint::overlaps(math, {a.minimum, a.maximum}, {b.minimum, b.maximum});
}

water_geometry::bounds combine(paint::arithmetic& math, const water_geometry::bounds& old,
                               const water_geometry::bounds& next) {
    const auto minimum = [&](const wide_rational& a, const wide_rational& b) {
        return math.compare(a, b) <= 0 ? a : b;
    };
    const auto maximum = [&](const wide_rational& a, const wide_rational& b) {
        return math.compare(a, b) >= 0 ? a : b;
    };
    return {{minimum(old.minimum.x, next.minimum.x), minimum(old.minimum.z, next.minimum.z)},
            {maximum(old.maximum.x, next.maximum.x), maximum(old.maximum.z, next.maximum.z)}};
}

} // namespace

class water_bounds_index::build {
  public:
    explicit build(water_bounds_index& target) : target_(target), math_(*std::pmr::new_delete_resource()) {}

    std::size_t append(std::span<std::size_t> ranks, bool split_x) {
        auto extent = target_.bounds_[ranks.front()];
        for (const auto rank : ranks.subspan(1))
            extent = combine(math_, extent, target_.bounds_[rank]);
        const auto current = target_.nodes_.size();
        const auto begin = static_cast<std::size_t>(ranks.data() - target_.order_.data());
        target_.nodes_.push_back({extent, begin, begin + ranks.size(), no_child, no_child});
        if (ranks.size() <= leaf_bounds)
            return current;

        const auto middle = ranks.size() / 2;
        std::ranges::sort(ranks, [&](auto a, auto b) {
            const auto& first = target_.bounds_[a].minimum;
            const auto& second = target_.bounds_[b].minimum;
            const auto order = split_x ? math_.compare(first.x, second.x) : math_.compare(first.z, second.z);
            return order == 0 ? a < b : order < 0;
        });
        const auto left = append(ranks.first(middle), !split_x);
        const auto right = append(ranks.subspan(middle), !split_x);
        target_.nodes_[current].left = left;
        target_.nodes_[current].right = right;
        return current;
    }

  private:
    water_bounds_index& target_;
    paint::arithmetic math_;
};

water_bounds_index::water_bounds_index(std::span<const water_geometry::bounds> bounds) : bounds_(bounds) {
    order_.reserve(bounds_.size());
    for (std::size_t rank = 0; rank < bounds_.size(); ++rank)
        order_.push_back(rank);
    if (!order_.empty())
        build(*this).append(order_, true);
}

template <typename Match>
std::vector<std::size_t> water_bounds_index::collect(Match match, water_pair_budget* budget) const {
    std::vector<std::size_t> result;
    if (nodes_.empty())
        return result;

    std::vector<std::size_t> pending{0};
    while (!pending.empty()) {
        if (budget != nullptr)
            budget->charge(1);
        const auto& next = nodes_[pending.back()];
        pending.pop_back();
        if (!match(next.extent))
            continue;
        if (next.left != no_child) {
            pending.push_back(next.left);
            pending.push_back(next.right);
            continue;
        }
        for (auto i = next.begin; i < next.end; ++i)
            if (match(bounds_[order_[i]]))
                result.push_back(order_[i]);
    }
    std::ranges::sort(result);
    return result;
}

std::vector<std::size_t> water_bounds_index::overlapping(const water_geometry::bounds& query,
                                                         water_pair_budget* budget) const {
    paint::arithmetic math(*std::pmr::new_delete_resource());
    return collect([&](const auto& box) { return overlaps(math, box, query); }, budget);
}

std::vector<std::size_t> water_bounds_index::containing(const wide_xz& point) const {
    paint::arithmetic math(*std::pmr::new_delete_resource());
    const auto contains = [&](const water_geometry::bounds& box) {
        return math.compare(box.minimum.x, point.x) <= 0 && math.compare(point.x, box.maximum.x) <= 0 &&
               math.compare(box.minimum.z, point.z) <= 0 && math.compare(point.z, box.maximum.z) <= 0;
    };
    return collect(contains, nullptr);
}

} // namespace khaoz::worlddata::map
