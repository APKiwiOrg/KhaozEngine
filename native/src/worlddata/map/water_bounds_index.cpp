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

std::size_t nodes_for(std::size_t count) noexcept {
    if (count == 0)
        return 0;
    if (count <= leaf_bounds)
        return 1;
    return 1 + nodes_for(count / 2) + nodes_for(count - count / 2);
}

} // namespace

class water_bounds_index::build {
  public:
    explicit build(water_bounds_index& target) : target_(target), math_(*std::pmr::new_delete_resource()) {}

    std::size_t append(std::span<std::size_t> ranks, bool split_x) {
        const auto initial = ranks.front();
        std::array extremes{initial, initial, initial, initial};
        const auto bounds = target_.bounds_;
        for (const auto rank : ranks.subspan(1)) {
            if (math_.compare(bounds[rank].minimum.x, bounds[extremes[0]].minimum.x) < 0)
                extremes[0] = rank;
            if (math_.compare(bounds[rank].minimum.z, bounds[extremes[1]].minimum.z) < 0)
                extremes[1] = rank;
            if (math_.compare(bounds[rank].maximum.x, bounds[extremes[2]].maximum.x) > 0)
                extremes[2] = rank;
            if (math_.compare(bounds[rank].maximum.z, bounds[extremes[3]].maximum.z) > 0)
                extremes[3] = rank;
        }
        const auto current = target_.nodes_.size();
        const auto begin = static_cast<std::size_t>(ranks.data() - target_.order_.data());
        target_.nodes_.push_back({extremes, begin, begin + ranks.size(), no_child, no_child});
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

water_geometry::bounds water_bounds_index::extent(const node& value) const noexcept {
    const auto& r = value.extremes;
    return {{bounds_[r[0]].minimum.x, bounds_[r[1]].minimum.z}, {bounds_[r[2]].maximum.x, bounds_[r[3]].maximum.z}};
}

water_bounds_index::water_bounds_index(std::span<const water_geometry::bounds> bounds,
                                       scene_acquisition_admission::workspace* work)
    : bounds_(bounds) {
    constexpr std::uint64_t node_bytes = 64;
    constexpr std::uint64_t rank_bytes = 8;
    static_assert(sizeof(node) <= node_bytes);
    static_assert(sizeof(std::size_t) <= rank_bytes);
    const auto nodes = nodes_for(bounds_.size());
    if (work)
        work->reserve(rank_bytes * bounds_.size() + node_bytes * nodes);
    nodes_.reserve(nodes);
    order_.reserve(bounds_.size());
    for (std::size_t rank = 0; rank < bounds_.size(); ++rank)
        order_.push_back(rank);
    if (!order_.empty())
        build(*this).append(order_, true);
}

std::vector<std::size_t> water_bounds_index::overlapping(const water_geometry::bounds& query,
                                                         water_pair_budget* budget) const {
    std::vector<std::size_t> result;
    if (nodes_.empty())
        return result;

    paint::arithmetic math(*std::pmr::new_delete_resource());
    std::vector<std::size_t> pending{0};
    while (!pending.empty()) {
        if (budget != nullptr)
            budget->charge(1);
        const auto& next = nodes_[pending.back()];
        pending.pop_back();
        if (!overlaps(math, extent(next), query))
            continue;
        if (next.left != no_child) {
            pending.push_back(next.left);
            pending.push_back(next.right);
            continue;
        }
        for (auto i = next.begin; i < next.end; ++i)
            if (overlaps(math, bounds_[order_[i]], query))
                result.push_back(order_[i]);
    }
    std::ranges::sort(result);
    return result;
}

} // namespace khaoz::worlddata::map
