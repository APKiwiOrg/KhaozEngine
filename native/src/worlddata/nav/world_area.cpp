#include "world_area.hpp"
#include "search_topology.hpp"
#include "world_ground.hpp"

#include <algorithm>

namespace khaoz::worlddata::nav {

bool world_area::contains(area_part part) const noexcept { return std::ranges::find(parts(), part) != parts().end(); }

void world_area::begin(const world_view& view, ends places) noexcept {
    world_ = view.owner.get();
    index_ = view.body;
    body_ = nullptr;
    parts_[0] = places.start;
    count_ = 1;
    cells_ = 0;
    uint32_t total = 0;
    for (std::size_t i = 0; i < count_; ++i) {
        const auto [place, label] = parts_[i];
        const auto* loaded = world_->find(place);
        if (!loaded || label >= block_body::crowded)
            return;
        total += loaded->bodies[index_].component_size(label);
        if (total > certificate_node_limit)
            return;
        const auto& joins = loaded->joined->joins[index_];
        for (const auto& way : std::ranges::equal_range(joins, label, {}, &area_join::own)) {
            const area_part other{way.to, way.other};
            if (way.other == not_loaded || other == places.goal)
                return;
            if (contains(other))
                continue;
            if (count_ == parts_.size())
                return;
            parts_[count_++] = other;
        }
    }
    cells_ = total;
    enter(0);
}

void world_area::enter(std::size_t part) noexcept {
    current_ = part;
    body_ = part < count_ ? &world_->find(parts_[part].place)->bodies[index_] : nullptr;
    column_ = 0;
    surface_ = end_ = 0;
}

void world_area::take_list(const path_world& world) noexcept {
    world_ = &world;
    if (body_)
        body_ = &world.find(parts_[current_].place)->bodies[index_];
}

std::optional<node> world_area::next(uint64_t most, uint64_t& columns) noexcept {
    for (uint64_t taken = 0; body_;) {
        const auto [place, label] = parts_[current_];
        while (surface_ < end_) {
            const auto surface = surface_++;
            if (!body_->stands(surface))
                continue;
            const auto rank = rank_++;
            if (body_->component(surface) != label)
                continue;
            const auto column = static_cast<int>(column_ - 1);
            return node{rank, place.x * block_side + column % block_side, place.z * block_side + column / block_side};
        }
        if (column_ == block_columns) {
            enter(current_ + 1);
            continue;
        }
        if (taken == most)
            break;
        ++taken;
        ++columns;
        const auto [first, count] =
            body_->columns().column(static_cast<int>(column_ % block_side), static_cast<int>(column_ / block_side));
        ++column_;
        surface_ = first;
        end_ = first + count;
        rank_ = 0;
    }
    return std::nullopt;
}

} // namespace khaoz::worlddata::nav
