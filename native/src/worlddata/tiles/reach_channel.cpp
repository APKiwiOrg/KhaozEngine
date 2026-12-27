#include "reach_channel.hpp"

#include "channel_inputs.hpp"
#include "common/fp_scope.hpp"
#include "ground_lattice.hpp"
#include "placement.hpp"
#include "walk_extents.hpp"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <memory>
#include <tuple>
#include <vector>

namespace khaoz::worlddata::tiles {
namespace {

constexpr double infinite = std::numeric_limits<double>::infinity();

/// The box of a deck on one axis, in tiles from the centre of its footprint.
class tile_span {
  public:
    // A NaN corner does not count. An endless deck has others that reach as far.
    void add(double offset) noexcept {
        low_ = std::min(low_, offset);
        high_ = std::max(high_, offset);
    }

    /// Takes the centre in tiles from the origin of the requested region. A shared edge is enough.
    [[nodiscard]] bool meets_region(double centre) const noexcept {
        // Rounding puts an offset at most one double off, so it goes outward by one. The sum can then lose no deck,
        // because the way from the centre to an edge is a double itself.
        return centre + std::nextafter(low_, -infinite) <= region_edge &&
               centre + std::nextafter(high_, infinite) >= 0.0;
    }

  private:
    double low_ = infinite, high_ = -infinite;
};

/// An extent can be infinite, and nothing of it is left on an axis that it is square to.
double on_axis(double extent, double axis) noexcept { return axis == 0.0 ? 0.0 : extent * axis; }

double centre(std::int32_t tile, std::int32_t origin, std::int32_t size) noexcept {
    return static_cast<double>(std::int64_t{tile} - origin) + static_cast<double>(size) / 2.0;
}

/// The anchor and the turn of one object, in tiles from the origin of the requested region.
class deck_frame {
  public:
    deck_frame(const fp::FpScope& scope, const placement& placed, tile_origin origin) noexcept
        : size_(rotated_dimensions(placed.archetype, placed.object.rotation)),
          east_(centre(placed.object.x, origin.x, size_.x)), north_(centre(placed.object.z, origin.z, size_.z)),
          turn_(planar_basis(scope, placed)), metres_per_tile_(origin.metres_per_tile) {}

    /// Tests the box around the turned deck, so a deck at an odd angle can count from beside the region.
    [[nodiscard]] bool touches(const mesh_extents& deck) const noexcept {
        tile_span east, north;
        for (const double x : {deck.min_x, deck.max_x})
            for (const double z : {deck.min_z, deck.max_z}) {
                east.add((on_axis(x, turn_.cos) + on_axis(z, turn_.sin)) / metres_per_tile_);
                north.add((on_axis(x, turn_.sin) - on_axis(z, turn_.cos)) / metres_per_tile_);
            }
        return east.meets_region(east_) && north.meets_region(north_);
    }

  private:
    tile_dimensions size_;
    double east_, north_;
    basis turn_;
    double metres_per_tile_;
};

/// Adds what one region holds on the plane. It reads no height, which the check of a Reach request does not cover.
void add_decks(const fp::FpScope& scope, const product_view& view, const region_block& body, tile_origin origin,
               std::int32_t plane, std::vector<surface_source>& sources, product_outcome& outcome) {
    for (std::size_t slot = 0; slot < object_count(body); ++slot) {
        const auto held = object_at(body, slot, outcome);
        if (!held)
            return;
        const auto object = borrowed(held);
        const auto* archetype = object.plane == plane ? find_archetype(*view.catalog, object.archetype_id) : nullptr;
        const auto slots = archetype ? slots_of(*archetype) : surface_slots{};
        if (slots.empty())
            continue;
        const deck_frame frame(scope, {*archetype, object}, origin);
        for (std::size_t surface = 0; surface < slots.size(); ++surface)
            if (const auto deck = deck_of(scope, *archetype, slots[surface], origin.metres_per_tile);
                deck && frame.touches(*deck))
                sources.push_back(
                    {body.coord, plane, static_cast<std::uint32_t>(slot), static_cast<std::uint32_t>(surface)});
    }
}

struct reach_rows {
    std::vector<surface_source> sources;
    reach_channel channel;

    explicit reach_rows(std::uint64_t generation) noexcept : channel{generation, {}} {}
    reach_rows(const reach_rows&) = delete;
    reach_rows& operator=(const reach_rows&) = delete;
};

} // namespace

std::shared_ptr<const reach_channel> build_reach_channel(const fp::FpScope& scope, const product_view& view,
                                                         std::uint64_t generation, region_coord region,
                                                         std::int32_t plane, product_outcome& outcome) {
    const auto rows = std::make_shared<reach_rows>(generation);
    auto& sources = rows->sources;
    const auto origin = region_origin(view, region);
    const auto inputs = inputs_of(scope, *view.snapshot, region, tile_channel::Reach);
    for (const auto searched : inputs.regions.searched(view)) {
        if (const auto* body = view.resident(searched))
            add_decks(scope, view, *body, origin, plane, sources, outcome);
        if (outcome.failed())
            return nullptr;
    }
    std::ranges::sort(sources, {}, [](const surface_source& source) {
        return std::tuple(source.region.rx, source.region.rz, source.plane, source.object_slot, source.surface_slot);
    });
    rows->channel.sources = sources;
    return {rows, &rows->channel};
}

} // namespace khaoz::worlddata::tiles
