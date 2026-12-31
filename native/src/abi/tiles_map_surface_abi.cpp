#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_product_io.hpp"
#include "worlddata/tiles/map_surface.hpp"
#include "worldstore_tokens.hpp"

#include <array>
#include <cstring>
#include <memory>
#include <utility>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

token_table<map_surface, token_kind::tile_map_surface> surfaces;
} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_open_map_surface(khaoz_worldstore_token lease,
                                                     const khaoz_tiles_read_context* context, std::int32_t plane,
                                                     khaoz_worldstore_token* surface, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (!clear_product_records(std::array{output_range(context)}, {}, surface, refusal))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        std::shared_ptr<const version> owner;
        if (const auto status = acquire_product(lease, context, product_need::catalog, owner, *refusal);
            status != KHAOZ_OK || !owner)
            return status;
        product_outcome outcome;
        if (!check_plane(product_view_of(*owner, product_need::catalog), plane, outcome))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        return surfaces.insert(std::make_shared<map_surface>(std::move(owner), plane), *surface);
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_read_map_surface(khaoz_worldstore_token surface, khaoz_tiles_map_grid grid,
                                                     khaoz_tiles_map_cell* cells, std::uint32_t count,
                                                     khaoz_tiles_product_outcome* outcome) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (!clear_product_records({}, std::array{output_range(cells, count)}, outcome) || !valid_map_grid(grid, count))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        std::shared_ptr<map_surface> owner;
        if (const auto status = surfaces.acquire(surface, owner); status != KHAOZ_OK)
            return status;
        product_outcome failure;
        const auto rows = owner->sample(scope, grid, failure);
        *outcome = outcome_record(failure);
        if (!rows.empty())
            std::memcpy(cells, rows.data(), rows.size() * sizeof(*cells));
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_release_map_surface(khaoz_worldstore_token surface) {
    return khaoz::abi::guard([&] { return surfaces.erase(surface); });
}
