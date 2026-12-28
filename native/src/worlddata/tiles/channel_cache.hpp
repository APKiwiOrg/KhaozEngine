#pragma once

#include "../store/product_cache.hpp"
#include "../store/product_flight.hpp"
#include "khaoz/worlddata/tiles_read.hpp"

#include <atomic>
#include <cstdint>
#include <memory>
#include <utility>

namespace khaoz::worlddata::tiles {

/// Names the world description where a channel has its mask bit. It is the last bit of a kind, so no channel gets it.
inline constexpr std::uint32_t description_product = 0x8000;
/// The same for the interiors, with the bit before it.
inline constexpr std::uint32_t interiors_product = 0x4000;

/// Takes a region and a plane as they were asked, unwrapped, and leaves out what the product does not depend on.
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
            product_flights::reach(flight_step::building, key);
            return build(source, stamp);
        };
        // The second look comes after the start, so it finds what another build has stored since the first.
        auto shared = flights_.share<Product>(key, snapshot,
                                              [&](const std::atomic<bool>& retired) { return look(make, &retired); });
        into = std::move(shared.product);
        return shared.status;
    }

    /// Lets go of every generation of the product and of those that are being built.
    template <class Product> void retire(product_key key) {
        // Freed after the lock, because a product can end here.
        [[maybe_unused]] const auto dropped =
            flights_.retire<Product>(key, [&] { return products_.detach<Product>(key); });
    }

  private:
    // Whoever takes both locks takes that of the flights first.
    product_flights flights_;
    product_cache products_;
};

struct tile_product_cache::impl {
    channel_cache channels;
};

} // namespace khaoz::worlddata::tiles
