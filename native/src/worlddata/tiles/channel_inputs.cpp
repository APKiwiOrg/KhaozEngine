#include "channel_inputs.hpp"

#include "../store/product_cache.hpp"
#include "common/fp_scope.hpp"
#include "version_facts.hpp"

#include <algorithm>
#include <stdexcept>

namespace khaoz::worlddata::tiles {
namespace {

/// From the southwest tile of a region.
struct tile_step {
    std::int32_t east, north;
};

constexpr std::array<tile_step, 9> ring_steps{{{0, 0},
                                               {-1, 0},
                                               {region_edge, 0},
                                               {0, -1},
                                               {0, region_edge},
                                               {-1, -1},
                                               {region_edge, -1},
                                               {-1, region_edge},
                                               {region_edge, region_edge}}};

/// The rim of a pool ends at the far edges. Only its northwest corner looks west, while the north region is missing.
constexpr std::array<tile_step, 5> rim_steps{
    {{0, 0}, {region_edge, 0}, {0, region_edge}, {region_edge, region_edge}, {-1, region_edge}}};

region_list regions_at(region_coord region, std::span<const tile_step> steps) {
    const auto x = wrap_multiply(region.rx, region_edge), z = wrap_multiply(region.rz, region_edge);
    region_list regions;
    regions.add(region);
    for (const auto [east, north] : steps)
        regions.add(region_of(wrap_add(x, east), wrap_add(z, north)));
    return regions;
}

/// Up to here an anchor that is computed in float world coordinates misses its tile by at most one.
constexpr std::int32_t farthest_region = 32768;

bool is_central(region_coord region) noexcept {
    const auto within = [](std::int32_t axis) { return axis >= -farthest_region && axis <= farthest_region; };
    return within(region.rx) && within(region.rz);
}

/// Whether the ring is enough, decided only by blocks that both lists name.
bool is_near(const fp::FpScope& scope, const version& snapshot, region_coord region, bool decks) {
    if (!is_central(region) || !is_compact(scope, snapshot).value_or(false))
        return false;
    if (!snapshot.find(tile_key(strays_kind)))
        return true;
    const auto* own = decks ? nullptr : find_region(snapshot, region);
    return own && !holds_stray(*own);
}

/// The same for ground cover. A solid that ends in a far region belongs to the region of its anchor.
bool is_cover_near(const fp::FpScope& scope, const version& snapshot, region_coord region) {
    return is_central(region) && !snapshot.find(tile_key(strays_kind)) &&
           is_cover_compact(scope, snapshot).value_or(false);
}

} // namespace

region_list region_list::of_every_region() noexcept {
    region_list regions;
    regions.every_ = true;
    return regions;
}

void region_list::add(region_coord region) {
    if (std::ranges::find(named(), region) == named().end())
        named_.at(count_++) = region;
}

region_list ring_around(region_coord region) { return regions_at(region, ring_steps); }

channel_inputs inputs_of(const fp::FpScope& scope, const version& snapshot, region_coord region,
                         std::uint32_t channel) {
    const auto near_or_every = [&](bool decks) {
        return is_near(scope, snapshot, region, decks) ? ring_around(region) : region_list::of_every_region();
    };
    switch (channel) {
    case tile_channel::Height:
        return {.geometry = true, .regions = ring_around(region), .sources = true};
    case tile_channel::Ground:
        return {.geometry = true, .regions = ring_around(region)};
    case tile_channel::Water:
        return {.geometry = true, .catalog = true, .regions = regions_at(region, rim_steps)};
    case tile_channel::Walk:
    case tile_channel::Objects:
        return {.geometry = true, .catalog = true, .regions = near_or_every(false)};
    case tile_channel::Reach:
        return {.geometry = true, .catalog = true, .strays = true, .regions = near_or_every(true)};
    case tile_channel::Cover:
    case tile_channel::CoverFlat:
        return {.geometry = true,
                .catalog = true,
                .strays = true,
                .foliage = true,
                .regions =
                    is_cover_near(scope, snapshot, region) ? ring_around(region) : region_list::of_every_region()};
    case tile_channel::Materials:
    case tile_channel::Archetypes:
        return {.catalog = true};
    default:
        throw std::invalid_argument("A list belongs to one channel");
    }
}

std::uint64_t channel_generation(const fp::FpScope& scope, const version& snapshot, const region_read_request& request,
                                 std::uint32_t channel) {
    const auto inputs = inputs_of(scope, snapshot, request.region, channel);
    std::array<block_key, 4 + 2 * region_list::capacity> keys{};
    std::size_t count = 0;
    const auto add = [&](bool listed, tile_kind kind, region_coord region = {}) {
        if (listed)
            keys.at(count++) = tile_key(kind, region);
    };
    add(inputs.geometry, geometry_kind);
    add(inputs.catalog, catalog_kind);
    add(inputs.strays, strays_kind);
    add(inputs.foliage, foliage_kind);
    for (const auto region : inputs.regions.named()) {
        add(true, region_kind, region);
        add(inputs.sources, source_kind, region);
    }
    const auto newest = product_generation(std::span(keys).first(count), snapshot);
    return inputs.regions.holds_every() ? std::max(newest, snapshot.newest_change(tile_key(region_kind))) : newest;
}

std::uint64_t description_generation(const version& snapshot) {
    constexpr std::array keys{tile_key(geometry_kind), tile_key(order_kind)};
    return std::max(product_generation(keys, snapshot), snapshot.newest_change(tile_key(source_kind)));
}

std::uint64_t interiors_generation(const version& snapshot) {
    constexpr std::array keys{tile_key(geometry_kind), tile_key(catalog_kind), tile_key(order_kind)};
    return std::max(product_generation(keys, snapshot), snapshot.newest_change(tile_key(region_kind)));
}

} // namespace khaoz::worlddata::tiles
