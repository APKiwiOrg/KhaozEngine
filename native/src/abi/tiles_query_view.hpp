#pragma once

#include "tiles_product_io.hpp"

#include <array>
#include <atomic>
#include <memory>
#include <utility>

namespace khaoz::worlddata::tiles {

class held_tile_queries {
  public:
    held_tile_queries(std::shared_ptr<const version> owner, product_need need)
        : owner_(std::move(owner)), view_(product_view_of(*owner_, need)) {}

    [[nodiscard]] product_view read() const { return view_; }
    [[nodiscard]] const tile_geometry& geometry() const noexcept { return view_.geometry; }
    [[nodiscard]] const region_block* resident(region_coord coord) const {
        constexpr auto mask = side - 1;
        const auto col = static_cast<unsigned>(coord.rx) & mask, row = static_cast<unsigned>(coord.rz) & mask;
        auto& entry = regions_[row * side + col];
        const auto* body = entry.load(std::memory_order_relaxed);
        if (body && body->coord == coord)
            return body;
        body = find_region(*owner_, coord);
        if (body)
            entry.store(body, std::memory_order_relaxed);
        return body;
    }

  private:
    static constexpr auto side = 4U;
    std::shared_ptr<const version> owner_;
    const product_view view_;
    mutable std::array<std::atomic<const region_block*>, side * side> regions_{};
};

template <class Result, class Read>
[[nodiscard]] khaoz_status answer_held_query(const void* view, Result* answer, khaoz_tiles_product_outcome* outcome,
                                             Read read) {
    const auto* source = static_cast<const held_tile_queries*>(view);
    const std::array inputs{output_range(source)};
    if (!clear_product_records(inputs, {}, answer, outcome))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    product_outcome failure;
    const auto result = read(*source, failure);
    if (failure.failed())
        *outcome = outcome_record(failure);
    else
        *answer = result;
    return KHAOZ_OK;
}

} // namespace khaoz::worlddata::tiles
