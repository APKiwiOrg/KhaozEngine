#include "goal_blocks.hpp"

#include <algorithm>

namespace khaoz::worlddata::nav {

void goal_blocks::note(const path_world& world, const goal_box& columns) {
    rows_.clear();
    if (columns.x0 > columns.x1 || columns.z0 > columns.z1)
        return;
    const auto first = block_of(columns.x0, columns.z0);
    const auto last = block_of(columns.x1, columns.z1);
    for (int z = first.z; z <= last.z; ++z)
        for (int x = first.x; x <= last.x; ++x)
            if (const auto* loaded = world.find({x, z}))
                rows_.push_back({loaded->place, loaded->facts->source().hash});
}

bool goal_blocks::same_in(const path_world& next) const noexcept {
    return std::ranges::all_of(rows_, [&](const entry& row) {
        const auto* loaded = next.find(row.place);
        return loaded && loaded->facts->source().hash == row.hash;
    });
}

} // namespace khaoz::worlddata::nav
