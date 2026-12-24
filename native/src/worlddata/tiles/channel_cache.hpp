#pragma once

#include "../store/product_cache.hpp"
#include "khaoz/worlddata/tiles_read.hpp"

#include <cstdint>
#include <memory>
#include <utility>

namespace khaoz::worlddata::tiles {

/// Names the world description where a channel has its mask bit. It is the last bit of a kind, so no channel gets it.
inline constexpr std::uint32_t description_product = 0x8000;

/// Region and plane go in as they were asked, unwrapped. A product of the whole world has one key for all of them.
[[nodiscard]] product_key cache_key(std::uint32_t product, region_coord region = {}, std::int32_t plane = 0) noexcept;

/// The finished tile products of one document.
class channel_cache {
  public:
    /// The first document binds the cache. False for any other one.
    [[nodiscard]] bool bind_lineage(const version& snapshot) { return products_.bind_lineage(snapshot); }

    /// Finds the product of this key and generation, or builds it. A build that throws leaves no entry.
    template <class Product, class Build>
    [[nodiscard]] std::shared_ptr<const Product> find_or_build(product_key key, std::uint64_t generation,
                                                               const version& snapshot, Build&& build) {
        return products_.get_or_build<Product>(key, given_generation{generation}, snapshot, std::forward<Build>(build));
    }

    /// Lets go of every generation of the product.
    template <class Product> void retire(product_key key) { static_cast<void>(products_.detach<Product>(key)); }

  private:
    product_cache products_;
};

struct tile_product_cache::impl {
    channel_cache channels;
};

} // namespace khaoz::worlddata::tiles
