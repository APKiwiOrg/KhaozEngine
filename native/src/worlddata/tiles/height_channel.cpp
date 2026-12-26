#include "height_channel.hpp"

#include "common/fp_scope.hpp"
#include "ground_lattice.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <memory>

namespace khaoz::worlddata::tiles {
namespace {

struct height_rows {
    std::array<corner_result, height_channel::stride * height_channel::stride> corners{};
    height_channel channel;

    height_rows(std::uint64_t generation, tile_origin origin) noexcept : channel{generation, origin, corners} {}
    height_rows(const height_rows&) = delete;
    height_rows& operator=(const height_rows&) = delete;
};

} // namespace

std::shared_ptr<const height_channel> build_height_channel(const fp::FpScope& scope, const product_view& view,
                                                           std::uint64_t generation, region_coord region,
                                                           std::int32_t plane, product_outcome& outcome) {
    constexpr auto first = -height_channel::halo, last = region_edge + height_channel::halo;
    const auto origin = region_origin(view, region);
    const auto rows = std::make_shared<height_rows>(generation, origin);
    std::size_t next = 0;
    for (auto z = first; z <= last; ++z)
        for (auto x = first; x <= last; ++x) {
            const tile_coord tile{wrap_add(origin.x, x), wrap_add(origin.z, z), plane};
            auto& corner = rows->corners.at(next++);
            corner = strict_corner(scope, view, tile, outcome);
            corner.legacy = legacy_corner(scope, view, tile, outcome);
            if (outcome.failed())
                return nullptr;
        }
    return {rows, &rows->channel};
}

} // namespace khaoz::worlddata::tiles
