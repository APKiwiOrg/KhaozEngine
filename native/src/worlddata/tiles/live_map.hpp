#pragma once

#include "native_block.hpp"
#include "tile_math.hpp"

#include <atomic>
#include <cstdint>
#include <memory>
#include <shared_mutex>
#include <span>
#include <unordered_map>
#include <vector>

namespace khaoz::worlddata::tiles {

static_assert(std::atomic_ref<std::uint16_t>::is_always_lock_free);
static_assert(std::atomic_ref<std::uint16_t>::required_alignment == alignof(std::uint16_t));

/// A published flag is shared with other threads, even while the region table is held still.
[[nodiscard]] inline std::uint16_t read_live_flag(const std::uint16_t& value) noexcept {
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-const-cast): The live view borrows mutable flag memory.
    return std::atomic_ref(const_cast<std::uint16_t&>(value)).load(std::memory_order_relaxed);
}

inline void write_live_flag(std::uint16_t& value, std::uint16_t bits) noexcept {
    std::atomic_ref(value).store(bits, std::memory_order_relaxed);
}

struct live_map_change {
    region_coord region;
    /// Empty to take the region out.
    std::shared_ptr<const native_block> flags;
};

struct live_flag_change {
    std::uint16_t* flag;
    std::uint16_t value;
};

/// Collision flags by region, found in constant time however many regions there are. One thread changes it.
class live_map {
    using flag_block = std::shared_ptr<const native_block>;
    struct region_hash {
        [[nodiscard]] std::size_t operator()(region_coord region) const noexcept;
    };
    using region_table = std::unordered_map<region_coord, flag_block, region_hash>;

    struct region_swap {
        region_coord region;
        flag_block replacement;
        region_table::node_type node;
    };

  public:
    explicit live_map(std::int32_t plane_count);

    [[nodiscard]] std::int32_t plane_count() const noexcept;

    /// All changes or none. Waits until no reading is open.
    void set_regions(std::span<const live_map_change> changes);

    class prepared_regions {
      private:
        friend class live_map;
        std::vector<region_swap> changes_;
        std::uint64_t before_ = 0, after_ = 0;
    };

    /// Reserves room for either direction and retains the nodes needed to add a region.
    [[nodiscard]] prepared_regions prepare(std::span<const live_map_change> changes);

    /// Swaps the prepared nodes and flags with the live values if no intervening write has changed this revision.
    [[nodiscard]] bool exchange(prepared_regions& prepared, std::span<live_flag_change> flags) noexcept;

    /// Waits until any reading already open has closed.
    void wait_for_readers() const;

    /// Writable flags of every plane of a stored region, or nothing. Only for the thread that changes the map.
    [[nodiscard]] std::uint16_t* writable(region_coord region) noexcept;

    /// Keeps the set of regions and their memory still for one question on any thread. A flag may change meanwhile.
    class reading {
      public:
        explicit reading(const live_map& map);
        [[nodiscard]] std::int32_t plane_count() const noexcept;
        /// Flags of every plane of a stored region, or nothing.
        [[nodiscard]] const std::uint16_t* flags(region_coord region) const noexcept;

      private:
        const live_map* map_;
        std::shared_lock<std::shared_mutex> hold_;
    };

  private:
    void check_block(const flag_block& flags) const;
    [[nodiscard]] const std::uint16_t* flags(region_coord region) const noexcept;

    std::int32_t plane_count_;
    mutable std::shared_mutex mutex_;
    region_table regions_;
    std::uint64_t revision_ = 0, next_revision_ = 0;
};

} // namespace khaoz::worlddata::tiles
