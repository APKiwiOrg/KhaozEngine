#pragma once

#include "block_facts.hpp"
#include "map.hpp"

#include <bit>
#include <utility>

namespace khaoz::worlddata::nav {

/// The whole number below a quotient, also for a negative one.
template <int32_t By> [[nodiscard]] constexpr int32_t floored(int32_t value) noexcept {
    return value / By - static_cast<int32_t>(value % By < 0);
}

/// The block that holds a column, given from the first column of another block.
[[nodiscard]] constexpr block_place block_at(block_place from, int x, int z) noexcept {
    return {from.x + floored<block_side>(x), from.z + floored<block_side>(z)};
}

[[nodiscard]] constexpr bool same_square(block_place a, block_place b) noexcept {
    constexpr auto square = floored<square_side_blocks>;
    return square(a.x) == square(b.x) && square(a.z) == square(b.z);
}

struct stand_at {
    int x, z;
    uint8_t rank;
    uint32_t stand, surface, first_note;
};

/// Visits the stands of a block in their order, column by column and from below.
template <class Visit> void for_stands(const column_facts& columns, const body_facts& body, Visit visit) {
    stand_at at{};
    for (std::size_t column = 0; column < columns.counts.size(); ++column) {
        at.x = static_cast<int>(column % block_side);
        at.z = static_cast<int>(column / block_side);
        at.rank = 0;
        for (unsigned i = 0; i < columns.counts[column]; ++i, ++at.surface) {
            if (body.stands[at.surface] == 0)
                continue;
            visit(std::as_const(at));
            at.first_note += static_cast<uint32_t>(std::popcount(body.noted[at.stand]));
            ++at.stand;
            ++at.rank;
        }
    }
}

/// Visits each link with the stand that it leaves.
template <class Visit> void for_links(const column_facts& columns, const body_facts& body, Visit visit) {
    std::size_t next = 0;
    for_stands(columns, body, [&](const stand_at& at) {
        for (; next < body.links.size() && body.links[next].stand == at.stand; ++next)
            visit(at, body.links[next]);
    });
}

/// What a stand notes for one direction, or what holds without a note.
[[nodiscard]] inline uint8_t noted_rank(uint8_t unnoted, const body_facts& body, const stand_at& at,
                                        std::size_t to) noexcept {
    const unsigned noted = body.noted[at.stand];
    if ((noted >> to & 1u) == 0)
        return unnoted;
    return body.notes[at.first_note + static_cast<unsigned>(std::popcount(noted & ((1u << to) - 1)))];
}

} // namespace khaoz::worlddata::nav
