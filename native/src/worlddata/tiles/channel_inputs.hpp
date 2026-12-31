#pragma once

#include "product_read.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>

namespace khaoz::worlddata::tiles {

/// The regions that a channel reads. It names a few, resident or not, or stands for every region of the world.
class region_list {
  public:
    /// The requested region and the nine around its origin.
    static constexpr std::size_t capacity = 10;

    [[nodiscard]] static region_list of_every_region() noexcept;

    /// Skips a region that the list already names.
    void add(region_coord region);

    [[nodiscard]] bool holds_every() const noexcept { return every_; }
    /// Empty when the list stands for every region.
    [[nodiscard]] std::span<const region_coord> named() const& noexcept { return std::span(named_).first(count_); }
    /// Where a builder looks for bodies: in the named regions, or in all residents in the order of the document.
    [[nodiscard]] resident_order_view searched(const product_view& view) const& noexcept {
        return every_ ? view.order : resident_order_view(named());
    }
    // The spans point into the list, and a range-for does not keep a temporary list alive.
    std::span<const region_coord> named() const&& = delete;
    resident_order_view searched(const product_view& view) const&& = delete;

  private:
    std::array<region_coord, capacity> named_{};
    std::size_t count_ = 0;
    bool every_ = false;
};

/// The blocks that the rows of one channel rest on. A builder reads no others.
struct channel_inputs {
    bool geometry = false, catalog = false, strays = false, foliage = false;
    region_list regions{};
    /// The source blocks of the named regions, which tell an unloaded region from an absent one.
    bool sources = false;
};

/// The requested region and the nine around its wrapped origin.
[[nodiscard]] region_list ring_around(region_coord region);

/// The one list for the stamp, the check and the builder of a channel, for a version that passed the check.
[[nodiscard]] channel_inputs inputs_of(const fp::FpScope& scope, const version& snapshot, region_coord region,
                                       std::uint32_t channel);

/// The newest change of the listed blocks, removed ones included. It changes whenever a row of the channel does.
[[nodiscard]] std::uint64_t channel_generation(const fp::FpScope& scope, const version& snapshot,
                                               const region_read_request& request, std::uint32_t channel);

/// The same for the world description, which rests on the geometry, the residents and every source block.
[[nodiscard]] std::uint64_t description_generation(const version& snapshot);

/// The same for the interiors, which rest on the geometry, the catalog, the order and every region body.
[[nodiscard]] std::uint64_t interiors_generation(const version& snapshot);

} // namespace khaoz::worlddata::tiles
