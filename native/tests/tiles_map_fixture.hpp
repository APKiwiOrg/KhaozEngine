#pragma once

#include "khaoz/khaoz_tiles.h"
#include "tiles_product_fixture.hpp"
#include "worlddata/tiles/collision_map.hpp"
#include "worlddata/tiles/tile_math.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <iterator>
#include <optional>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::test {

using flag_list = std::vector<std::uint16_t>;

struct map_row {
    tiles::region_coord region;
    std::optional<flag_list> flags;
};

struct map_input {
    std::vector<map_row> rows;
    std::vector<tiles::region_coord> order;
    std::int32_t planes;
};

struct raw_flag {
    std::size_t index;
    std::uint16_t bits;
};

[[nodiscard]] inline flag_list flat(std::size_t planes, const std::vector<raw_flag>& set = {}) {
    flag_list flags(planes * tiles::plane_tiles);
    for (const auto& [index, bits] : set)
        flags.at(index) = bits;
    return flags;
}

/// Regions (3,0), (-1,2) and (0,0) in that order, with raw bits on both planes.
[[nodiscard]] inline map_input two_plane_map() {
    constexpr tiles::region_coord east{3, 0}, north_west{-1, 2}, origin{0, 0};
    return {{{east, flat(2, {{0, 2}, {4095, 0x4000}})},
             {north_west, flat(2, {{4096 + 2 * 64 + 5, 0xffff}})},
             {origin, flat(2, {{64, 8}, {8191, 0x8000}})}},
            {east, north_west, origin},
            2};
}

/// The records of one map patch. They borrow the input's flags and each other.
struct map_request {
    std::vector<khaoz_tiles_map_region> regions;
    std::vector<khaoz_tiles_region_coord> order;
    khaoz_tiles_map_patch patch{};

    map_request(const map_input& input, const khaoz_tiles_publication_info& base) {
        for (const auto& [region, flags] : input.rows) {
            auto& row = regions.emplace_back();
            row.key = {region.rx, region.rz};
            row.action = static_cast<std::uint8_t>(flags ? KHAOZ_TILES_UPSERT : KHAOZ_TILES_REMOVE);
            if (flags) {
                row.flags = flags->data();
                row.flag_count = static_cast<std::uint32_t>(flags->size());
            }
        }
        for (const auto region : input.order)
            order.push_back({region.rx, region.rz});
        patch.byte_size = static_cast<std::uint32_t>(sizeof(patch));
        patch.abi_version = KHAOZ_NATIVE_ABI_VERSION;
        patch.lineage = base.lineage;
        patch.expected_base = base.generation;
        patch.regions = regions.data();
        patch.order = order.data();
        patch.region_count = static_cast<std::uint32_t>(regions.size());
        patch.order_count = static_cast<std::uint32_t>(order.size());
        patch.plane_count = input.planes;
    }
    map_request(const map_request&) = delete;
    map_request& operator=(const map_request&) = delete;
};

/// One document that only khaoz_tiles_patch_collision_map writes.
class exported_map {
  public:
    [[nodiscard]] khaoz_worldstore_token token() const noexcept { return owner_.token; }
    [[nodiscard]] const khaoz_tiles_publication_info& last() const noexcept { return last_; }
    [[nodiscard]] product_publication current() const { return {owner_.token, last_}; }

    void publish(const map_input& input) {
        const map_request request(input, last_);
        khaoz_tiles_publication_info info{};
        khaoz_tiles_refusal refusal{};
        REQUIRE(khaoz_tiles_patch_collision_map(owner_.token, &request.patch, &info, &refusal) == KHAOZ_OK);
        REQUIRE(refusal.present == 0);
        last_ = info;
    }

  private:
    OwnedWorldDocument owner_;
    khaoz_tiles_publication_info last_{};
};

struct map_copy {
    std::int32_t planes = 0;
    std::vector<tiles::region_coord> keys;
    flag_list flags;

    bool operator==(const map_copy&) const = default;

    [[nodiscard]] bool stores(tiles::region_coord region) const {
        return std::ranges::find(keys, region) != keys.end();
    }

    [[nodiscard]] std::uint16_t at(tiles::tile_coord tile) const {
        const auto region = tiles::region_of(tile.x, tile.z);
        if (tile.plane < 0 || tile.plane >= planes || !stores(region))
            return tiles::blocked_flags;
        const auto slot = std::distance(keys.begin(), std::ranges::find(keys, region));
        const auto plane =
            static_cast<std::size_t>(slot) * static_cast<std::size_t>(planes) + static_cast<std::size_t>(tile.plane);
        const auto local = tiles::floor_mod(tile.z, 64) * 64 + tiles::floor_mod(tile.x, 64);
        return flags.at(plane * tiles::plane_tiles + static_cast<std::size_t>(local));
    }
};

/// An admission refusal carries its reason alone.
inline void check_reason(const khaoz_tiles_refusal& refusal, khaoz_tiles_admission_reason reason) {
    CHECK(refusal.present == 1);
    CHECK(refusal.family == KHAOZ_TILES_FAMILY_ADMISSION);
    CHECK(refusal.has_reason == 1);
    CHECK(refusal.reason == reason);
    CHECK(refusal.scalar_presence == 0);
    CHECK(refusal.detail == 0);
}

/// What a map holds once an input that writes every listed region is published.
[[nodiscard]] inline map_copy expected_copy(const map_input& input) {
    map_copy copy{input.planes, input.order, {}};
    for (const auto region : input.order) {
        const auto row = std::ranges::find(input.rows, region, &map_row::region);
        REQUIRE(row != input.rows.end());
        const auto& flags = tiles::required_row(row->flags);
        copy.flags.insert(copy.flags.end(), flags.begin(), flags.end());
    }
    return copy;
}

/// Sizes a map read, then fills it on the same lease.
[[nodiscard]] inline map_copy copy_map(khaoz_worldstore_token lease, const khaoz_tiles_read_context& context) {
    khaoz_tiles_map_buffers buffers{};
    khaoz_tiles_map_counts counts{};
    khaoz_tiles_refusal refusal{};
    const auto sized = khaoz_tiles_read_map(lease, &context, &buffers, &counts, &refusal);
    REQUIRE(refusal.present == 0);
    REQUIRE(sized == (counts.keys_required == 0 ? KHAOZ_OK : KHAOZ_ERROR_INSUFFICIENT_CAPACITY));
    std::vector<khaoz_tiles_region_coord> keys(counts.keys_required);
    map_copy copy;
    copy.flags.resize(counts.flags_required);
    buffers = {keys.data(), copy.flags.data(), counts.keys_required, counts.flags_required};
    REQUIRE(khaoz_tiles_read_map(lease, &context, &buffers, &counts, &refusal) == KHAOZ_OK);
    REQUIRE(refusal.present == 0);
    REQUIRE(counts.keys_written == keys.size());
    REQUIRE(counts.flags_written == copy.flags.size());
    copy.planes = counts.plane_count;
    for (const auto& key : keys)
        copy.keys.push_back({key.rx, key.rz});
    return copy;
}

} // namespace khaoz::test
