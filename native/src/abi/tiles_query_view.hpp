#pragma once

#include "tiles_product_io.hpp"
#include "worlddata/tiles/walk_rows.hpp"

#include <array>
#include <memory>
#include <utility>

namespace khaoz::worlddata::tiles {

class held_tile_queries {
  public:
    held_tile_queries(const fp::FpScope& scope, std::shared_ptr<const version> owner, product_need need)
        : owner_(std::move(owner)), view_(product_view_of(*owner_, need)),
          walk_reach_(view_.catalog ? walk_reach(scope, *view_.catalog, view_.geometry.tile_size) : -1) {}

    [[nodiscard]] product_view read() const {
        auto read_view = view_;
        read_view.resident_cache = &regions_;
        return read_view;
    }
    [[nodiscard]] const tile_geometry& geometry() const noexcept { return view_.geometry; }
    [[nodiscard]] const region_block* resident(region_coord coord) const { return regions_.find(*owner_, coord); }
    [[nodiscard]] std::int32_t surface_reach() const noexcept { return walk_reach_; }
    [[nodiscard]] bool has_catalog() const noexcept { return view_.catalog != nullptr; }

  private:
    std::shared_ptr<const version> owner_;
    const product_view view_;
    std::int32_t walk_reach_;
    resident_read_cache regions_;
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
