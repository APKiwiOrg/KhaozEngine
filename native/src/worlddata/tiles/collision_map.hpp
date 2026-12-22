#pragma once

#include "../store/document.hpp"
#include "admission.hpp"
#include "khaoz/worlddata/tiles_read.hpp"
#include "manifest_input.hpp"
#include "tile_math.hpp"

#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <vector>

namespace khaoz::worlddata::tiles {

/// Tiles in one plane of a region.
inline constexpr std::size_t plane_tiles = std::size_t{region_edge} * region_edge;
/// What a tile without storage reads as, the managed TileCollisionFlags.Blocked.
inline constexpr std::uint16_t blocked_flags = 1;

struct map_layout {
    std::int32_t plane_count = 0;
    /// The managed map's enumeration order, which reuses the slots of removed keys. Never sorted.
    std::vector<region_coord> order;
    bool operator==(const map_layout&) const = default;
};

struct map_region_change {
    region_coord region;
    /// Every plane of the region by plane, then Z, then X. An empty optional removes the region.
    std::optional<std::span<const std::uint16_t>> flags;
};

struct map_patch {
    /// The publication this one replaces. Both are zero for the first.
    std::uint64_t lineage = 0, expected_base = 0;
    std::int32_t plane_count = 0;
    std::span<const map_region_change> regions;
    /// Every region the map holds after the changes, each once.
    std::span<const region_coord> order;
};

/// Publishes a flag map under the writer's registered lineage. A denied patch returns KHAOZ_OK with its reason.
[[nodiscard]] khaoz_status apply_map_patch(document& owner, std::uint64_t lineage, const map_patch& patch,
                                           khaoz_tiles_publication_info& info, refusal_detail& refusal);

[[nodiscard]] admission_result admit_map(const version& snapshot, const khaoz_tiles_read_context& context);

/// Borrows one admitted map version, which must outlive the view.
struct collision_map_view {
    const version* snapshot;
    std::int32_t plane_count;
    std::span<const region_coord> order;

    /// Every plane of a stored region, or nothing.
    [[nodiscard]] const std::vector<std::uint16_t>* flags(region_coord region) const;
};

[[nodiscard]] collision_map_view map_view(const version& snapshot);

struct map_copy_sizes {
    std::uint32_t keys = 0, flags = 0;
    bool operator==(const map_copy_sizes&) const = default;
};

/// The counts of a whole map copy, or nothing when either one passes 32 bits.
[[nodiscard]] std::optional<map_copy_sizes> copy_sizes(std::uint64_t region_count, std::int32_t plane_count) noexcept;

/// The raw bits at a world tile, or blocked_flags outside the stored regions and planes.
[[nodiscard]] std::uint16_t flags_at(const collision_map_view& map, tile_coord tile);

} // namespace khaoz::worlddata::tiles
