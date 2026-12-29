#pragma once

#include "paint_clip.hpp"
#include "prism_coverage_work.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <memory_resource>
#include <optional>
#include <span>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map::prism_coverage {

using paint::arithmetic;
using paint::bounds;
using paint::polygon;
using polygon_view = std::span<const wide_xz>;
using height = std::variant<exact_value, surface_triangle>;

struct vertical_bounds {
    height lower;
    std::optional<height> upper;
};

struct occupied_piece {
    std::size_t owner;
    polygon_view points;
    bounds extent;
    vertical_bounds vertical;
    bool canonical_floor = false;
};

[[nodiscard]] bool is_rectangle(polygon_view points, const bounds& extent);
[[nodiscard]] std::optional<exact_value> covered_floor(arithmetic& math, const bounds& room,
                                                       const occupied_piece& parent);

[[nodiscard]] bool overlaps_height(const occupied_piece& first, const occupied_piece& second,
                                   occupied_clip_work* work = nullptr);
[[nodiscard]] polygon intersect(arithmetic& math, paint::intersection input, std::pmr::memory_resource& storage,
                                occupied_clip_work* work);

[[nodiscard]] wide_rational at(arithmetic& math, const height& plane, wide_xz point);
[[nodiscard]] wide_rational twice_area(arithmetic& math, polygon_view points);
[[nodiscard]] polygon copy_polygon(polygon_view points, std::pmr::memory_resource& storage);

struct height_test {
    const height& above;
    const height& below;
};

[[nodiscard]] polygon clip_height(arithmetic& math, polygon_view points, height_test test,
                                  std::pmr::memory_resource& storage);
[[nodiscard]] bool strictly_above(arithmetic& math, polygon_view points, height_test test);

struct polygon_difference {
    polygon_view subject;
    polygon_view cutter;
};

void subtract(arithmetic& math, polygon_difference input, std::pmr::vector<polygon>& out,
              std::pmr::memory_resource& storage);

class bounds_index {
  public:
    bounds_index(arithmetic& math, std::span<const bounds> boxes);

    template <typename Admit>
    [[nodiscard]] std::vector<std::uint32_t> overlapping(arithmetic& math, const bounds& query, Admit admit) const {
        if (nodes_.empty())
            return {};
        std::size_t count = 0;
        auto measure = [&count](std::size_t) { ++count; };
        collect(math, query, 0, measure);
        admit(count, sizeof(std::uint32_t));
        std::vector<std::uint32_t> result;
        result.reserve(count);
        auto append = [&result](std::size_t row) { result.push_back(static_cast<std::uint32_t>(row)); };
        collect(math, query, 0, append);
        std::ranges::sort(result);
        return result;
    }

  private:
    struct node {
        bounds extent;
        std::size_t first;
        std::size_t last;
        std::size_t right = 0;
    };

    template <typename Visit>
    void collect(arithmetic& math, const bounds& query, std::size_t index, Visit& visit) const {
        const auto& entry = nodes_[index];
        if (!paint::overlaps(math, entry.extent, query))
            return;
        if (entry.right == 0) {
            for (const auto row : std::span(order_).subspan(entry.first, entry.last - entry.first)) {
                if (paint::overlaps(math, boxes_[row], query))
                    visit(row);
            }
            return;
        }
        collect(math, query, entry.right, visit);
        collect(math, query, index + 1, visit);
    }

    void build(arithmetic& math, std::size_t first, std::size_t last, bool split_x);

    std::span<const bounds> boxes_;
    std::vector<std::size_t> order_;
    std::vector<node> nodes_;
};

} // namespace khaoz::worlddata::map::prism_coverage
