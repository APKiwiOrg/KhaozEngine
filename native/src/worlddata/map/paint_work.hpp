#pragma once

#include "paint_clip.hpp"
#include "paint_regions.hpp"

#include <algorithm>

namespace khaoz::worlddata::map::paint {

struct unmeasured_work final : std::exception {
    unmeasured_work(std::string_view name, std::int32_t maximum) noexcept : budget(name), limit(maximum) {}

    std::string_view budget;
    std::int32_t limit;
};

[[noreturn]] inline void refuse_unmeasured(std::string_view budget, std::int32_t limit) {
    throw unmeasured_work(budget, limit);
}

inline void require_count(std::int64_t value, std::int64_t limit, std::string_view budget) {
    if (value > limit)
        reject(refusal(refusal_reason::work_capacity_exceeded).budget(budget).limit(limit).actual_count(value));
}

struct polygon_count {
    std::int64_t faces = 0;
    std::int64_t vertices = 0;

    void add(std::size_t size) noexcept {
        ++faces;
        vertices += static_cast<std::int64_t>(size);
    }
};

class work {
  public:
    explicit work(const space_refinement_limits& limits) noexcept : limits(limits) {}

    void pair(std::int64_t count = 1) {
        if (count > 0 && count > remaining_pairs())
            require_count(pairs_ + 1 + remaining_pairs(), limits.pair_checks, "MaxPairChecks");
        pairs_ += count;
    }
    [[nodiscard]] std::int64_t remaining_pairs() const noexcept {
        return std::max(std::int64_t{0}, static_cast<std::int64_t>(limits.pair_checks) - pairs_);
    }
    void source(std::size_t vertices) {
        sources_.add(vertices);
        polygons(sources_);
    }
    void emit(std::size_t vertices) {
        regions_.add(vertices);
        polygons(regions_);
    }
    void polygons(polygon_count count) const {
        require_count(count.faces, limits.faces, "MaxRefinementFaces");
        require_count(count.vertices, limits.vertices, "MaxRefinementVertices");
    }

    const space_refinement_limits& limits;

  private:
    std::int64_t pairs_ = 0;
    polygon_count sources_;
    polygon_count regions_;
};

} // namespace khaoz::worlddata::map::paint
