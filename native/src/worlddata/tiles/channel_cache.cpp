#include "channel_cache.hpp"

#include "admission.hpp"

#include <array>
#include <cstdint>
#include <memory>

namespace khaoz::worlddata::tiles {
namespace {

struct channel_retirement {
    std::uint32_t channel;
    void (channel_cache::*retire)(product_key);
};
constexpr std::array<channel_retirement, 10> retirements{{
    {tile_channel::Height, &channel_cache::retire<height_channel>},
    {tile_channel::Ground, &channel_cache::retire<ground_channel>},
    {tile_channel::Walk, &channel_cache::retire<walk_channel>},
    {tile_channel::Reach, &channel_cache::retire<reach_channel>},
    {tile_channel::Water, &channel_cache::retire<water_channel>},
    {tile_channel::Materials, &channel_cache::retire<materials_channel>},
    {tile_channel::Objects, &channel_cache::retire<objects_channel>},
    {tile_channel::Archetypes, &channel_cache::retire<archetypes_channel>},
    {tile_channel::Cover, &channel_cache::retire<cover_channel>},
    {tile_channel::CoverFlat, &channel_cache::retire<cover_channel>},
}};

} // namespace

product_key cache_key(std::uint32_t product, region_coord region, std::int32_t plane) noexcept {
    constexpr auto world_products =
        tile_channel::Materials | tile_channel::Archetypes | description_product | interiors_product;
    constexpr auto region_products = tile_channel::Cover | tile_channel::CoverFlat;
    const auto area = tile_key(geometry_kind).area;
    const auto kind = static_cast<std::uint16_t>(product);
    if ((product & world_products) != 0)
        return {area, kind, 0, 0, 0};
    const auto level = (product & region_products) != 0 ? 0U : static_cast<std::uint32_t>(plane);
    return {area, kind, region.rx, region.rz, level};
}

tile_product_cache::tile_product_cache() : impl_(std::make_unique<impl>()) {}
tile_product_cache::~tile_product_cache() = default;

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The plane and the mask keep the order of a region request.
void tile_product_cache::retire(region_coord region, int32_t plane, uint32_t channels) noexcept {
    for (const auto& [channel, retire] : retirements)
        if ((channels & channel) != 0)
            (impl_->channels.*retire)(cache_key(channel, region, plane));
}

} // namespace khaoz::worlddata::tiles
