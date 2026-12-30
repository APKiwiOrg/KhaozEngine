#include "water_bounds_index.hpp"

#include "paint_clip.hpp"
#include "water_domain.hpp"

#include <algorithm>
#include <limits>
#include <memory_resource>

namespace khaoz::worlddata::map {
namespace {

constexpr std::size_t leaf_bounds = 8;
constexpr auto no_child = std::numeric_limits<std::size_t>::max();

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
        for (const auto rank : ranks.subspan(1)) {
            const auto bounds = target_.box(rank);
            if (math_.compare(bounds.minimum.x, target_.box(extremes[0]).minimum.x) < 0)
                extremes[0] = rank;
            if (math_.compare(bounds.minimum.z, target_.box(extremes[1]).minimum.z) < 0)
                extremes[1] = rank;
            if (math_.compare(bounds.maximum.x, target_.box(extremes[2]).maximum.x) > 0)
                extremes[2] = rank;
            if (math_.compare(bounds.maximum.z, target_.box(extremes[3]).maximum.z) > 0)
                extremes[3] = rank;
        }
        const auto current = target_.nodes_.size();
        const auto begin = static_cast<std::size_t>(ranks.data() - target_.order_.data());
        target_.nodes_.push_back({extremes, begin, begin + ranks.size(), no_child, no_child});
        if (ranks.size() <= leaf_bounds)
            return current;

        const auto middle = ranks.size() / 2;
        std::ranges::sort(ranks, [&](auto a, auto b) {
            const auto first = target_.box(a).minimum;
            const auto second = target_.box(b).minimum;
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

water_geometry::bounds water_bounds_index::box(std::size_t rank) const {
    if (const auto* pieces = std::get_if<std::span<const water_domain_piece>>(&source_)) {
        const auto& bounds = (*pieces)[rank].extent();
        return {wide_xz::from(bounds.minimum), wide_xz::from(bounds.maximum)};
    }
    return std::get<std::span<const water_geometry::bounds>>(source_)[rank];
}

water_geometry::bounds water_bounds_index::extent(const node& value) const {
    const auto& r = value.extremes;
    return {{box(r[0]).minimum.x, box(r[1]).minimum.z}, {box(r[2]).maximum.x, box(r[3]).maximum.z}};
}

water_bounds_index::water_bounds_index(std::span<const water_geometry::bounds> bounds,
                                       scene_acquisition_admission::workspace* work)
    : source_(bounds) {
    build_table(work);
}

water_bounds_index::water_bounds_index(std::span<const water_domain_piece> pieces,
                                       scene_acquisition_admission::workspace* work)
    : source_(pieces) {
    build_table(work);
}

void water_bounds_index::build_table(scene_acquisition_admission::workspace* work) {
    const auto count = std::visit([](auto view) { return view.size(); }, source_);
    constexpr std::uint64_t node_bytes = 64;
    constexpr std::uint64_t rank_bytes = 8;
    static_assert(sizeof(node) <= node_bytes);
    static_assert(sizeof(std::size_t) <= rank_bytes);
    const auto nodes = nodes_for(count);
    if (work)
        work->reserve(rank_bytes * count + node_bytes * nodes);
    nodes_.reserve(nodes);
    order_.reserve(count);
    for (std::size_t rank = 0; rank < count; ++rank)
        order_.push_back(rank);
    if (!order_.empty())
        build(*this).append(order_, true);
}

std::vector<std::uint32_t> water_bounds_index::overlapping(const water_geometry::bounds& query,
                                                           water_pair_budget* budget,
                                                           scene_acquisition_admission::workspace* work) const {
    std::vector<std::uint32_t> result;
    if (nodes_.empty())
        return result;

    paint::arithmetic math(*std::pmr::new_delete_resource());
    std::array<std::size_t, std::numeric_limits<std::size_t>::digits> pending{};
    std::size_t depth = 1;
    std::size_t reserved = 0;
    constexpr std::uint64_t candidate_bytes = 4;
    static_assert(sizeof(std::uint32_t) == candidate_bytes);
    while (depth != 0) {
        if (budget != nullptr)
            budget->charge(1);
        const auto& next = nodes_[pending[--depth]];
        if (!water_geometry::overlaps(math, extent(next), query))
            continue;
        if (next.left != no_child) {
            pending[depth++] = next.left;
            pending[depth++] = next.right;
            continue;
        }
        for (auto i = next.begin; i < next.end; ++i) {
            const auto rank = order_[i];
            if (!water_geometry::overlaps(math, box(rank), query))
                continue;
            if (work && result.size() == reserved) {
                const auto next_reserve = reserved == 0 ? 4 : reserved * 2;
                work->reserve(candidate_bytes * next_reserve);
                result.reserve(next_reserve);
                work->release(candidate_bytes * reserved);
                reserved = next_reserve;
            }
            result.push_back(static_cast<std::uint32_t>(rank));
        }
    }
    std::ranges::sort(result);
    return result;
}

} // namespace khaoz::worlddata::map
