#include "water_channel.hpp"

#include "common/fp_scope.hpp"
#include "ground_lattice.hpp"
#include "water_bodies.hpp"

#include <cstdint>
#include <memory>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

struct water_rows {
    water_product water;
    water_channel channel;

    water_rows(std::uint64_t generation, tile_origin origin, water_product&& found) noexcept
        : water(std::move(found)), channel{generation, origin, water.bodies, water.rectangles} {}
    water_rows(const water_rows&) = delete;
    water_rows& operator=(const water_rows&) = delete;
};

} // namespace

std::shared_ptr<const water_channel> build_water_channel(const fp::FpScope& scope, const product_view& view,
                                                         std::uint64_t generation, region_coord region,
                                                         std::int32_t plane, product_outcome& outcome) {
    auto water = region_water(scope, view, region, plane, outcome);
    if (outcome.failed())
        return nullptr;
    const auto rows = std::make_shared<water_rows>(generation, region_origin(view, region), std::move(water));
    return {rows, &rows->channel};
}

} // namespace khaoz::worlddata::tiles
