#include "world_ground.hpp"
#include "footprint_geometry.hpp"
#include "search_topology.hpp"

#include <cmath>
#include <limits>

namespace khaoz::worlddata::nav {

bool rank_probe::step(const world_ground& ground, khaoz_nav_vector point) noexcept {
    rank_ = ground.nearest_rank(point);
    return true;
}

world_ground::area_walk::area_walk(const world_view& view, uint32_t area) noexcept
    : world_(view.owner.get()), index_(view.body), area_(area) {
    enter(area);
}

void world_ground::area_walk::enter(uint32_t part) noexcept {
    const auto& [area, next, block, cells, parts, label] = world_->areas(index_).at(part);
    const auto& loaded = world_->blocks()[block];
    body_ = &loaded.bodies[index_];
    first_ = {loaded.place.x * block_side, loaded.place.z * block_side};
    part_ = next;
    label_ = label;
    column_ = 0;
    surface_ = end_ = 0;
}

std::optional<node> world_ground::area_walk::next(uint64_t most, uint64_t& columns) noexcept {
    for (uint64_t taken = 0; body_;) {
        while (surface_ < end_) {
            const auto surface = surface_++;
            if (!body_->stands(surface))
                continue;
            const auto rank = rank_++;
            if (body_->component(surface) != label_)
                continue;
            const auto at = static_cast<int>(column_ - 1);
            return node{rank, first_.x + at % block_side, first_.z + at / block_side};
        }
        if (column_ == block_columns) {
            if (part_ == area_)
                body_ = nullptr;
            else
                enter(part_);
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

search_state world_ground::refusal(const search_request& request) noexcept {
    if (!finite(request.start))
        return search_state::invalid_start;
    return valid_goal(request.goal) ? search_state::ready : search_state::invalid_goal;
}

const block_body* world_ground::body_at(int x, int z) const noexcept {
    const auto place = block_of(x, z);
    if (!last_ || last_->place != place) {
        const auto* found = world().find(place);
        if (!found) {
            if (!lacking_ && world().exists(place))
                lacking_ = place;
            return nullptr;
        }
        last_ = found;
    }
    return &last_->bodies[view_.body];
}

uint8_t world_ground::nearest_rank(khaoz_nav_vector point) const noexcept {
    const auto column = world().column_of(point.x, point.z);
    if (!column)
        return 0;
    const auto* body = body_at(column->x, column->z);
    if (!body)
        return 0;
    const auto [first, count] = body->columns().column(in_block_of(column->x), in_block_of(column->z));
    float nearest = std::numeric_limits<float>::infinity();
    uint8_t picked = 0;
    uint8_t rank = 0;
    for (uint32_t surface = first; surface < first + count; ++surface) {
        if (!body->stands(surface))
            continue;
        if (const float distance = std::abs(point.y - body->resting(surface)); distance < nearest) {
            nearest = distance;
            picked = rank;
        }
        ++rank;
    }
    return picked;
}

std::optional<node> world_ground::snapped(khaoz_nav_vector point, int32_t rank, bool /*inside*/) const noexcept {
    const auto column = world().column_of(point.x, point.z);
    if (!column)
        return std::nullopt;
    const node cell{rank, column->x, column->z};
    return allowed(cell) ? std::optional(cell) : std::nullopt;
}

bool world_ground::allowed(node cell) const noexcept {
    const auto* body = body_at(cell.x, cell.z);
    return body && cell.layer >= 0 &&
           static_cast<unsigned>(cell.layer) < body->stand_count(in_block_of(cell.x), in_block_of(cell.z)) &&
           (view_.areas == 0 || !refused(cell));
}

bool world_ground::refused(node cell) const noexcept {
    const auto* body = body_at(cell.x, cell.z);
    if (!body)
        return true;
    const auto surface = body->surface_of({in_block_of(cell.x), in_block_of(cell.z), static_cast<uint8_t>(cell.layer)});
    return body->refused(surface, view_.areas).cell;
}

khaoz_nav_vector world_ground::feet(node cell) const noexcept { return feet(open(footing_at(cell), cell), cell); }

uint32_t world_ground::area_of(node cell) const noexcept {
    const auto* there = world().find(block_of(cell.x, cell.z));
    if (!there)
        return no_component;
    const auto& body = there->bodies[view_.body];
    const auto surface = body.surface_of({in_block_of(cell.x), in_block_of(cell.z), static_cast<uint8_t>(cell.layer)});
    return world()
        .areas(view_.body)
        .area_of(static_cast<std::size_t>(there - world().blocks().data()), body.component(surface));
}

} // namespace khaoz::worlddata::nav
