#include "path_world.hpp"
#include "piece_refusal.hpp"

#include <algorithm>

namespace khaoz::worlddata::nav {
namespace {

block_place square_of_row(const loaded_block& row) noexcept { return square_of(row.place); }

/// A mismatch names the outdated reader. The other file is also suspect without consistent evidence in reverse.
bool agrees_in_reverse(const path_world& world, block_place reader_square, const block_source& source) {
    bool agreed = false;
    for (const auto& relied : source.relied) {
        if (square_of(relied.place) != reader_square)
            continue;
        if (const auto* actual = world.stored(relied.place)) {
            if (actual->facts->digest() != relied.digest)
                return false;
            agreed = true;
        }
    }
    return agreed;
}

} // namespace

void path_world::check_revisions() {
    auto first = blocks_.begin();
    while (first != blocks_.end()) {
        const auto square = square_of(first->place);
        const auto last =
            std::upper_bound(first, blocks_.end(), square,
                             [](block_place place, const loaded_block& row) { return place < square_of_row(row); });
        const auto& source = first->facts->source();
        for (auto row = first + 1; row != last; ++row)
            if (row->facts->source().hash != source.hash)
                refuse_piece(KHAOZ_NAV_PIECE_REASON_REVISION,
                             {KHAOZ_NAV_PIECE_BLOCKS, 0, row->place.x * block_side, row->place.z * block_side});

        for (const auto& relied : source.relied) {
            const auto* actual = stored(relied.place);
            if (!actual || actual->facts->digest() == relied.digest)
                continue;
            for (auto row = first; row != last; ++row)
                row->bodies = nullptr;
            if (const auto other = square_of(relied.place);
                !agrees_in_reverse(*this, square, actual->facts->source())) {
                const auto rows = std::ranges::equal_range(blocks_, other, {}, square_of_row);
                for (auto& row : rows)
                    row.bodies = nullptr;
            }
        }
        first = last;
    }
}

} // namespace khaoz::worlddata::nav
