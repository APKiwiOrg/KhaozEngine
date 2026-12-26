#include "walk_channel.hpp"

#include "common/fp_scope.hpp"
#include "ground_lattice.hpp"
#include "walk_rows.hpp"

#include <cstdint>
#include <memory>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

struct walk_rows {
    walk_product product;
    walk_channel channel;

    walk_rows(std::uint64_t generation, tile_origin origin, walk_product placed) noexcept
        : product(std::move(placed)), channel{generation, origin, product.surfaces, product.text_utf16le} {}
    walk_rows(const walk_rows&) = delete;
    walk_rows& operator=(const walk_rows&) = delete;
};

} // namespace

std::shared_ptr<const walk_channel> build_walk_channel(const fp::FpScope& scope, const product_view& view,
                                                       std::uint64_t generation, region_coord region,
                                                       std::int32_t plane, product_outcome& outcome) {
    auto placed = place_walk_rows(scope, view, region, plane, outcome);
    if (outcome.failed())
        return nullptr;
    const auto rows = std::make_shared<walk_rows>(generation, region_origin(view, region), std::move(placed));
    return {rows, &rows->channel};
}

} // namespace khaoz::worlddata::tiles
