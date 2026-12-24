#pragma once

#include "../store/product_cache.hpp"
#include "channel_flight.hpp"
#include "khaoz/worlddata/tiles_read.hpp"

#include <atomic>
#include <cstdint>
#include <memory>
#include <utility>

namespace khaoz::worlddata::tiles {

/// Names the world description where a channel has its mask bit. It is the last bit of a kind, so no channel gets it.
inline constexpr std::uint32_t description_product = 0x8000;

/// Region and plane go in as they were asked, unwrapped. A product of the whole world has one key for all of them.
[[nodiscard]] product_key cache_key(std::uint32_t product, region_coord region = {}, std::int32_t plane = 0) noexcept;

/// The finished tile products of one document and the builds that run for it.
class channel_cache {
  public:
    /// The first document binds the cache. False for any other one.
    [[nodiscard]] bool bind_lineage(const version& snapshot) { return products_.bind_lineage(snapshot); }

    /// Finds the product of this key and generation, waits for its running build, or builds it.
    template <class Product, class Build>
    [[nodiscard]] khaoz_status find_or_build(product_key key, std::uint64_t generation, const version& snapshot,
                                             const Build& build, std::shared_ptr<const Product>& into) {
        const auto look = [&](const auto& otherwise, const std::atomic<bool>* retired) {
            return products_.get_or_build<Product>(key, given_generation{generation}, snapshot, otherwise, retired);
        };
        into = look([](const version&, std::uint64_t) { return std::shared_ptr<const Product>(); }, nullptr);
        if (into)
            return KHAOZ_OK;
        const auto make = [&](const version& source, std::uint64_t stamp) {
            channel_flights::reach(flight_step::building, key);
            return build(source, stamp);
        };
        // The second look comes after the start, so it finds what another build has stored since the first.
        auto shared =
            flights_.share(key, snapshot, [&](const std::atomic<bool>& retired) { return look(make, &retired); });
        into = std::static_pointer_cast<const Product>(std::move(shared.product));
        return shared.status;
    }

    /// Whether this thread is inside a build of this cache, where another read could wait for itself.
    [[nodiscard]] bool building_here() const noexcept { return flights_.building_here(); }

    /// Lets go of every generation of the product and of those that are being built.
    template <class Product> void retire(product_key key) {
        // Freed after the lock, because a product can end here.
        [[maybe_unused]] const auto dropped = flights_.retire(key, [&] { return products_.detach<Product>(key); });
    }

  private:
    // Whoever takes both locks takes that of the flights first.
    channel_flights flights_;
    product_cache products_;
};

struct tile_product_cache::impl {
    channel_cache channels;
};

} // namespace khaoz::worlddata::tiles
