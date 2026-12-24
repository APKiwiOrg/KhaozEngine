#include "khaoz/worlddata/tiles_read.hpp"

#include "abi/abi_guard.hpp"
#include "archetypes_channel.hpp"
#include "channel_cache.hpp"
#include "channel_inputs.hpp"
#include "common/fp_scope.hpp"
#include "ground_channel.hpp"
#include "height_channel.hpp"
#include "materials_channel.hpp"
#include "objects_channel.hpp"
#include "product_read.hpp"
#include "reach_channel.hpp"
#include "region_request.hpp"
#include "walk_channel.hpp"
#include "water_channel.hpp"
#include "world_description.hpp"

#include <cstdint>
#include <memory>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

template <class Channel>
using region_builder = std::shared_ptr<const Channel> (*)(const fp::FpScope&, const product_view&, std::uint64_t,
                                                          region_coord, std::int32_t, product_outcome&);
template <class Channel> using catalog_builder = std::shared_ptr<const Channel> (*)(const product_view&, std::uint64_t);

/// Reads the channels of one request that has passed the check, one after the other up to the first that fails. All
/// that it builds share one view.
class region_reader {
  public:
    region_reader(channel_cache& cache, const fp::FpScope& scope, const version& snapshot,
                  const region_read_request& request)
        : cache_(cache), scope_(scope), request_(request), view_(product_view_of(snapshot, product_need::catalog)) {}

    template <class Channel>
    void read(std::uint32_t channel, region_builder<Channel> build, std::shared_ptr<const Channel>& into) {
        fill(channel, into, [&](const version&, std::uint64_t generation) {
            product_outcome outcome;
            auto built = build(scope_, view_, generation, request_.region, request_.plane, outcome);
            if (outcome.failed())
                throw std::logic_error("The request check admitted a region that cannot be read");
            return built;
        });
    }

    template <class Channel>
    void read(std::uint32_t channel, catalog_builder<Channel> build, std::shared_ptr<const Channel>& into) {
        fill(channel, into, [&](const version&, std::uint64_t generation) { return build(view_, generation); });
    }

    [[nodiscard]] khaoz_status status() const noexcept { return status_; }

  private:
    template <class Channel, class Build>
    void fill(std::uint32_t channel, std::shared_ptr<const Channel>& into, const Build& build) {
        if (status_ != KHAOZ_OK || (request_.mask & channel) == 0)
            return;
        const auto& snapshot = *view_.snapshot;
        const auto generation = channel_generation(scope_, snapshot, request_, channel);
        status_ = cache_.find_or_build<Channel>(cache_key(channel, request_.region, request_.plane), generation,
                                                snapshot, build, into);
    }

    channel_cache& cache_;
    const fp::FpScope& scope_;
    const region_read_request& request_;
    product_view view_;
    khaoz_status status_ = KHAOZ_OK;
};

/// The last step of a read that has passed the check of its request, before it looks anything up.
khaoz_status enter_cache(channel_cache& channels, const version& snapshot, const region_read_request& request,
                         region_read_refusal& refusal) {
    if (channels.building_here()) {
        refusal = {request, region_read_refusal_reason::ReentrantRead, false, {}};
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    }
    return channels.bind_lineage(snapshot) ? KHAOZ_OK : KHAOZ_ERROR_WRONG_OWNER;
}

} // namespace

khaoz_status read_region_products(tile_product_cache& cache, const version_lease& snapshot, region_read_request request,
                                  tile_region_products& result, region_read_refusal& refusal) noexcept {
    const fp::FpScope scope;
    result = {};
    refusal = {};
    tile_region_products found;
    const auto status = abi::guard([&]() -> khaoz_status {
        if (const auto checked = check_region_request(scope, snapshot, request, refusal); checked != KHAOZ_OK)
            return checked;
        auto& channels = cache.impl_->channels;
        if (const auto entered = enter_cache(channels, *snapshot, request, refusal); entered != KHAOZ_OK)
            return entered;
        region_reader reader(channels, scope, *snapshot, request);
        reader.read(tile_channel::Height, build_height_channel, found.height);
        reader.read(tile_channel::Ground, build_ground_channel, found.ground);
        reader.read(tile_channel::Walk, build_walk_channel, found.walk);
        reader.read(tile_channel::Reach, build_reach_channel, found.reach);
        reader.read(tile_channel::Water, build_water_channel, found.water);
        reader.read(tile_channel::Materials, build_materials_channel, found.materials);
        reader.read(tile_channel::Objects, build_objects_channel, found.objects);
        reader.read(tile_channel::Archetypes, build_archetypes_channel, found.archetypes);
        return reader.status();
    });
    if (status == KHAOZ_OK)
        result = std::move(found);
    return status;
}

khaoz_status read_world_description(tile_product_cache& cache, const version_lease& snapshot, uint64_t expected_lineage,
                                    std::shared_ptr<const world_description>& result,
                                    region_read_refusal& refusal) noexcept {
    const fp::FpScope scope;
    result.reset();
    refusal = {};
    return abi::guard([&]() -> khaoz_status {
        if (const auto checked = check_description_request(snapshot, expected_lineage, refusal); checked != KHAOZ_OK)
            return checked;
        auto& channels = cache.impl_->channels;
        region_read_request request{};
        request.expected_lineage = expected_lineage;
        if (const auto entered = enter_cache(channels, *snapshot, request, refusal); entered != KHAOZ_OK)
            return entered;
        return channels.find_or_build<world_description>(
            cache_key(description_product), description_generation(*snapshot), *snapshot,
            [](const version& source, std::uint64_t generation) {
                return build_world_description(product_view_of(source, product_need::world), generation);
            },
            result);
    });
}

} // namespace khaoz::worlddata::tiles
