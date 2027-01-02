#pragma once

#include "descent_facts.hpp"
#include "khaoz/khaoz_nav.h"
#include "worlddata/common/sha256.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <compare>
#include <cstddef>
#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::worlddata::nav {

inline constexpr int block_side = 64;
inline constexpr std::size_t block_columns = std::size_t{block_side} * block_side;
/// The blocks along a side of the square that shares a file, and their number.
inline constexpr int square_side_blocks = 4;
inline constexpr std::size_t square_blocks = std::size_t{square_side_blocks} * square_side_blocks;
inline constexpr int square_side = square_side_blocks * block_side;
/// The last square of the map format on each side of the origin. All cell centres are exact up to there.
inline constexpr int32_t farthest_square = 32'768;
/// The farthest column that a hop or a drop lands in. A stair leads to a neighbour.
inline constexpr int farthest_landing = 1024;
/// The view of every question with exclusions, beside the 32 views of one area.
inline constexpr uint8_t every_view = 32;
inline constexpr uint8_t no_rank = KHAOZ_NAV_NO_RANK;

/// A block of the path world, in blocks from its first column.
struct block_place {
    int32_t x, z;
    friend bool operator==(block_place, block_place) = default;
    friend auto operator<=>(block_place a, block_place b) noexcept { return a.z != b.z ? a.z <=> b.z : a.x <=> b.x; }
};

[[nodiscard]] constexpr std::size_t column_index(int x, int z) noexcept {
    return static_cast<std::size_t>(z) * block_side + static_cast<std::size_t>(x);
}
[[nodiscard]] constexpr bool in_block(int x, int z) noexcept {
    return x >= 0 && x < block_side && z >= 0 && z < block_side;
}

/// The surfaces of a block column by column, along X first and ascending in each.
struct column_facts {
    std::vector<uint8_t> counts;
    std::vector<khaoz_nav_surface> surfaces;
};

[[nodiscard]] inline bool same_bits(float a, float b) noexcept {
    return std::bit_cast<uint32_t>(a) == std::bit_cast<uint32_t>(b);
}

[[nodiscard]] inline bool same_columns(std::span<const khaoz_nav_surface> a,
                                       std::span<const khaoz_nav_surface> b) noexcept {
    return std::ranges::equal(a, b, [](const auto& first, const auto& second) {
        return same_bits(first.height, second.height) && same_bits(first.headroom, second.headroom) &&
               first.areas == second.areas;
    });
}

struct water_facts {
    uint16_t column;
    float height;
    uint32_t areas;
};

/// What a body has in place of some captured columns: nothing, the ground that its footprint reads, or only the heights
/// that it stands on.
enum class own_columns : uint8_t { none, ground, stands };

struct link_facts {
    uint32_t stand; ///< In the order of the block's stands.
    int16_t dx, dz;
    float landing; ///< The height at rest where the link ends.
    float price;
    uint32_t areas;
    uint8_t kind;
    uint8_t rank;
    bool terrain;

    /// Whether the file has a record of it.
    [[nodiscard]] bool descends() const noexcept { return kind == KHAOZ_NAV_LINK_DROP && terrain; }
};

/// What one view refuses, beside what the view of every question with exclusions refuses already.
struct refusal_facts {
    uint8_t view;
    std::vector<uint8_t> cells, steps; ///< For each stand.
    std::vector<uint8_t> links;
};

struct body_facts {
    own_columns own{};
    column_facts columns;        ///< All columns of the block, only when the body has own ones.
    std::vector<uint8_t> stands; ///< Whether the body may stand, for each surface of its columns.
    std::vector<uint8_t> steps;  ///< The raw steps of each stand.
    std::vector<uint8_t> noted;  ///< The directions of each stand that have a note.
    std::vector<uint8_t> notes;  ///< The noted ranks of the same layer, or no_rank.
    std::vector<float> resting;
    std::vector<link_facts> links;
    std::vector<refusal_facts> refusals;
    descent_facts descents;
};

struct block_facts {
    column_facts ground;
    std::vector<water_facts> water;
    std::vector<body_facts> bodies;

    /// The columns in which the ranks of a body count.
    [[nodiscard]] const column_facts& columns(std::size_t body) const noexcept {
        return bodies[body].own == own_columns::none ? ground : bodies[body].columns;
    }
};

struct body_identity {
    khaoz_nav_body numbers;
    std::array<uint8_t, 32> source; ///< The caller's digest of everything that shaped the body's facts.
};

/// Whether a drop can be tried out with these numbers.
[[nodiscard]] inline bool valid_trial(const khaoz_nav_drop_trial& trial) noexcept {
    const auto counts = [](uint32_t count) { return count > 0 && count < 0x80000000U; };
    return trial.slice_seconds > 0.0F && trial.slice_seconds < 0x1p31F && counts(trial.slices) &&
           counts(trial.live_faces);
}

/// Where a path world ends. No footprint may pass it.
struct world_edge {
    float min_x, min_z, max_x, max_z;
};

/// Where the columns of a path world lie.
struct column_frame {
    float cell_size, origin_x, origin_z;
    world_edge edge;
};

struct relied_block {
    block_place place;
    digest256 digest;
};

/// Everything that one file holds.
struct square_facts {
    int32_t x{}, z{};
    column_frame frame{};
    uint32_t rules{};
    std::vector<body_identity> bodies;
    std::vector<khaoz_nav_drop_trial> trials; ///< One for each body, as the names are.
    std::vector<descent_names> names;
    std::array<digest256, square_blocks> digests{};
    /// Blocks of other squares, by Z and X. A block without anything has a zero digest.
    std::vector<relied_block> relied;
    std::vector<block_facts> blocks;
    digest256 hash{}; ///< Of the file that the facts were read from.

    [[nodiscard]] block_place place(std::size_t block) const noexcept {
        const auto i = static_cast<int32_t>(block);
        return {x * square_side_blocks + i % square_side_blocks, z * square_side_blocks + i / square_side_blocks};
    }
};

/// The rank in a neighbour column that needs no note. Inside a block the column itself says that it has none.
[[nodiscard]] constexpr uint8_t unnoted_rank(uint8_t rank, bool same_block, unsigned stands_there) noexcept {
    return same_block && rank >= stands_there ? no_rank : rank;
}

} // namespace khaoz::worlddata::nav
