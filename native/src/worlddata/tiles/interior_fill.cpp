#include "abi/abi_guard.hpp"
#include "khaoz/worlddata/tiles_read.hpp"
#include "product_read.hpp"
#include "region_request.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

using refused = region_read_refusal_reason;

/// Finds a tile among the rows of a fill without an allocation. At most half of the slots are taken.
class row_index {
  public:
    explicit row_index(std::span<const tile_column> rows) noexcept : rows_(rows) {}

    /// The number of rows up to and with this tile, or a free slot that is zero.
    [[nodiscard]] std::uint16_t& slot_of(tile_column tile) noexcept {
        auto at = first_slot(tile);
        while (slots_[at] != 0 && rows_[slots_[at] - std::size_t{1}] != tile)
            at = (at + 1) % slots_.size();
        return slots_[at];
    }

  private:
    static constexpr unsigned slot_bits = 13;
    static_assert(std::size_t{1} << slot_bits == 2 * interior_fill::max_tiles);

    static std::size_t first_slot(tile_column tile) noexcept {
        const auto mixed =
            (static_cast<std::uint32_t>(tile.x) * 0x9e3779b1U) ^ (static_cast<std::uint32_t>(tile.z) * 0x85ebca77U);
        return mixed >> (32 - slot_bits);
    }

    std::span<const tile_column> rows_;
    std::array<std::uint16_t, std::size_t{1} << slot_bits> slots_{};
};

/// A fill that is cut off keeps the managed tiles only in this order.
constexpr std::array<tile_column, 4> neighbour_steps{{{-1, 0}, {1, 0}, {0, -1}, {0, 1}}};

/// Appends the tiles in the order in which they are reached, so the rows are their own queue. Stops at the first
/// failure.
void spread(const product_view& view, tile_coord seed, interior_fill& fill, product_outcome& outcome) {
    row_index rows(fill.tiles);
    const auto is_indoor = [&](tile_column tile) {
        const auto settings = tile_value(view, {tile.x, tile.z, seed.plane}, settings_layer, outcome);
        return (settings & tile_setting::Indoors) != 0;
    };
    const auto append = [&](tile_column tile) {
        fill.tiles[fill.tile_count++] = tile;
        rows.slot_of(tile) = static_cast<std::uint16_t>(fill.tile_count);
    };
    if (const tile_column first{seed.x, seed.z}; is_indoor(first))
        append(first);
    for (std::uint32_t next = 0; next < fill.tile_count; ++next)
        for (const auto [dx, dz] : neighbour_steps) {
            const auto x = far_edge(fill.tiles[next].x, dx), z = far_edge(fill.tiles[next].z, dz);
            if (!x || !z)
                continue;
            const tile_column tile{*x, *z};
            if (rows.slot_of(tile) != 0 || !is_indoor(tile)) {
                if (outcome.failed())
                    return;
                continue;
            }
            if (fill.tile_count == interior_fill::max_tiles) {
                fill.cut_off = true;
                return;
            }
            append(tile);
        }
}

/// Sorts the rows and measures them.
void finish(interior_fill& fill) {
    const auto rows = std::span(fill.tiles).first(fill.tile_count);
    if (rows.empty())
        return;
    std::ranges::sort(rows, {}, [](tile_column tile) { return std::pair(tile.z, tile.x); });
    const auto [west, east] = std::ranges::minmax(rows, {}, &tile_column::x);
    const auto south = rows.front().z;
    fill.bounds = {west.x, south, east.x - west.x + 1, rows.back().z - south + 1};
}

void clear(interior_fill& fill, std::int32_t plane) noexcept {
    fill.plane = plane;
    fill.tile_count = 0;
    fill.bounds = {};
    fill.cut_off = false;
}

} // namespace

khaoz_status fill_interior(const version_lease& snapshot, uint64_t expected_lineage, tile_coord seed,
                           interior_fill& result, region_read_refusal& refusal) noexcept {
    clear(result, seed.plane);
    refusal = {};
    const auto status = abi::guard([&]() -> khaoz_status {
        region_read_request request{};
        request.region = region_of(seed.x, seed.z);
        request.plane = seed.plane;
        request.expected_lineage = expected_lineage;
        if (const auto checked = check_description_request(snapshot, expected_lineage, refusal); checked != KHAOZ_OK) {
            if (refusal.reason != refused::None)
                refusal.request = request;
            return checked;
        }
        const auto view = product_view_of(*snapshot, product_need::world);
        product_outcome outcome;
        if (!check_plane(view, seed.plane, outcome)) {
            refusal = {request, refused::AbsentPlane, false, {}};
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        spread(view, seed, result, outcome);
        if (outcome.failed()) {
            refusal = {request, refused::ManagedOnlyInputs, true, tile_key(region_kind, outcome.region.value())};
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        finish(result);
        return KHAOZ_OK;
    });
    if (status != KHAOZ_OK)
        clear(result, seed.plane);
    return status;
}

} // namespace khaoz::worlddata::tiles
