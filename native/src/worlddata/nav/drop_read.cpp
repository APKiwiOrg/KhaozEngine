#include "drop_read.hpp"

#include <algorithm>

namespace khaoz::worlddata::nav {

std::optional<drop_facts> drop_read::find(node from, node to) const noexcept {
    const auto& ground = *ground_;
    if (closed(from.x, from.z) || closed(to.x, to.z) || !ground.allowed(from))
        return std::nullopt;
    const auto footing = ground.footing_at(from);
    const auto at = ground.open(footing, from);
    const auto links = world_ground::links(at);
    const auto link = std::ranges::find_if(links, [&](const block_link& row) {
        return row.kind == KHAOZ_NAV_LINK_DROP && world_ground::target(from, row) == to && ground.enters(at, from, row);
    });
    if (link == links.end() || !ground.has(to))
        return std::nullopt;
    const auto& source = footing.loaded->facts->source();
    const auto body = ground.selected().body;
    return drop_facts{ground.feet(from), ground.feet(to), source.trials[body],
                      footing.body,      &*link,          &source.names[body]};
}

world_columns::column drop_read::column(int x, int z) const noexcept {
    const auto first = ground_->world().first_column();
    const auto size = ground_->world().size();
    const int from_edge_x = x - first.x;
    const int from_edge_z = z - first.z;
    if (from_edge_x < 0 || from_edge_z < 0 || from_edge_x >= size.x || from_edge_z >= size.z || closed(x, z))
        return {};
    return ground_->columns().at(from_edge_x, from_edge_z);
}

} // namespace khaoz::worlddata::nav
