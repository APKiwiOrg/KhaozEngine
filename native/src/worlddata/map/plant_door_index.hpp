#pragma once

#include "ground_legacy.hpp"

#include <algorithm>
#include <cstddef>
#include <limits>
#include <new>
#include <optional>
#include <span>
#include <stdexcept>
#include <vector>

namespace khaoz::worlddata::map {

struct plant_door_bounds {
    double min_x;
    double min_z;
    double max_x;
    double max_z;

    [[nodiscard]] bool contains(float x, float z) const noexcept {
        return min_x <= x && x <= max_x && min_z <= z && z <= max_z;
    }

    [[nodiscard]] plant_door_bounds intersected(plant_door_bounds other) const noexcept {
        return {std::max(min_x, other.min_x), std::max(min_z, other.min_z), std::min(max_x, other.max_x),
                std::min(max_z, other.max_z)};
    }

    [[nodiscard]] plant_door_bounds united(plant_door_bounds other) const noexcept {
        return {std::min(min_x, other.min_x), std::min(min_z, other.min_z), std::max(max_x, other.max_x),
                std::max(max_z, other.max_z)};
    }
};

/// An optional spatial tree with at most two fixed-size rows per door.
class plant_door_index {
  public:
    template <typename BoundsAt> plant_door_index(std::size_t count, BoundsAt bounds_at) : count_(count) {
        if (count > nodes_.max_size() / 2)
            throw std::length_error("door index");
        nodes_.reserve(count * 2);
        for (std::size_t i = 0; i < count; ++i) {
            const auto box = bounds_at(i);
            common_ = i == 0 ? box : common_.intersected(box);
            nodes_.push_back({box, i, leaf});
        }
        if (count != 0)
            root_ = split(0, count);
    }

    [[nodiscard]] std::optional<std::span<const std::size_t>> query(float x, float z,
                                                                    std::vector<std::size_t>& hits) const noexcept {
        hits.clear();
        if (count_ == 0 || !nodes_[root_].box.contains(x, z))
            return std::span<const std::size_t>{};
        if (count_ >= min_dense_hits && common_.contains(x, z))
            return std::nullopt;
        const auto dense_at = std::max(min_dense_hits, count_ / 4);
        try {
            hits.reserve(std::min(count_, dense_at));
            if (!gather(root_, {x, z}, hits, dense_at))
                return std::nullopt;
            std::ranges::sort(hits);
            return std::span<const std::size_t>{hits};
        } catch (const std::bad_alloc&) {
            return std::nullopt;
        } catch (const std::length_error&) {
            return std::nullopt;
        }
    }

  private:
    static constexpr std::size_t min_dense_hits = 16;
    static constexpr auto leaf = std::numeric_limits<std::size_t>::max();

    struct node {
        plant_door_bounds box;
        std::size_t left;
        std::size_t right;
    };
    static_assert(sizeof(node) <= 48);

    std::vector<node> nodes_;
    plant_door_bounds common_{};
    std::size_t count_;
    std::size_t root_ = 0;

    [[nodiscard]] std::size_t split(std::size_t first, std::size_t stop) {
        if (first + 1 == stop)
            return first;
        auto area = nodes_[first].box;
        for (auto i = first + 1; i < stop; ++i)
            area = area.united(nodes_[i].box);
        const bool across = area.max_x - area.min_x >= area.max_z - area.min_z;
        const auto mid = first + (stop - first) / 2;
        const auto rows = std::span(nodes_).subspan(first, stop - first);
        std::nth_element(rows.begin(), rows.begin() + static_cast<std::ptrdiff_t>(mid - first), rows.end(),
                         [across](const node& a, const node& b) {
                             const double one = across ? a.box.min_x + a.box.max_x : a.box.min_z + a.box.max_z;
                             const double two = across ? b.box.min_x + b.box.max_x : b.box.min_z + b.box.max_z;
                             return one == two ? a.left < b.left : one < two;
                         });
        const auto left = split(first, mid);
        const auto right = split(mid, stop);
        nodes_.push_back({area, left, right});
        return nodes_.size() - 1;
    }

    [[nodiscard]] bool gather(std::size_t index, float_xz point, std::vector<std::size_t>& hits,
                              std::size_t dense_at) const {
        const auto& row = nodes_[index];
        if (!row.box.contains(point.x, point.z))
            return true;
        if (row.right == leaf) {
            hits.push_back(row.left);
            return hits.size() < dense_at;
        }
        return gather(row.left, point, hits, dense_at) && gather(row.right, point, hits, dense_at);
    }
};

} // namespace khaoz::worlddata::map
