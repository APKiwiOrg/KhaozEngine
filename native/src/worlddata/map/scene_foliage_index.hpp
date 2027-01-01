#pragma once

#include "membership_coordinates.hpp"

#include <cstddef>
#include <cstdint>
#include <functional>
#include <map>
#include <optional>
#include <queue>
#include <set>
#include <span>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {

struct foliage_bounds {
    double min_x;
    double min_z;
    double max_x;
    double max_z;

    [[nodiscard]] bool meets(foliage_bounds other) const noexcept;
    [[nodiscard]] foliage_bounds united(foliage_bounds other) const noexcept;
    [[nodiscard]] foliage_bounds padded(double distance) const noexcept;
    [[nodiscard]] foliage_bounds envelope() const noexcept;
};

[[nodiscard]] foliage_bounds foliage_envelope(const fp::FpScope& scope, membership_rect rectangle) noexcept;

struct foliage_hits {
    std::vector<std::size_t> rows;
    std::size_t candidates{};
};

struct foliage_query_progress {
    /// One mark for each row that a query can give.
    std::vector<std::uint32_t>& emitted;
    std::uint32_t epoch;
    void* state;
    void (*visit)(void*, std::size_t);
};

class scene_foliage_index {
  public:
    class growing_query;

    void build(std::span<const foliage_bounds> bounds);
    [[nodiscard]] foliage_hits query(foliage_bounds bounds, const foliage_query_progress* progress = nullptr) const;
    [[nodiscard]] std::span<const foliage_bounds> bounds() const noexcept { return bounds_; }

  private:
    struct bucket_span {
        std::int64_t min_x;
        std::int64_t min_z;
        std::int64_t max_x;
        std::int64_t max_z;

        [[nodiscard]] double cells() const noexcept;
    };
    [[nodiscard]] static bucket_span bucket_range(foliage_bounds bounds, double size) noexcept;

    struct bucket {
        std::size_t order{};
        std::vector<std::size_t> rows;
    };
    struct level {
        std::map<std::int64_t, std::map<std::int64_t, bucket>> by_z;
        std::size_t used{};
    };

    template <typename Visit> static void visit_buckets(const level& current_level, bucket_span range, Visit&& visit);

    std::vector<foliage_bounds> bounds_;
    std::vector<level> levels_;
};

class scene_foliage_index::growing_query {
  public:
    growing_query(const scene_foliage_index& index, foliage_bounds bounds);
    [[nodiscard]] std::vector<std::size_t> expand(double padding);

  private:
    void inspect(std::size_t row, foliage_bounds window, std::vector<std::size_t>& hits);

    const scene_foliage_index& index_;
    foliage_bounds bounds_;
    std::vector<std::optional<bucket_span>> ranges_;
    std::set<std::size_t> seen_;
    using pending = std::pair<double, std::size_t>;
    std::priority_queue<pending, std::vector<pending>, std::greater<>> later_;
};

} // namespace khaoz::worlddata::map
