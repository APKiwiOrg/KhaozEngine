#include "world_ground.hpp"
#include "footprint_geometry.hpp"
#include "search_topology.hpp"

#include <algorithm>
#include <cmath>
#include <cstdlib>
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

uint8_t world_ground::nearest_rank(khaoz_nav_vector point) const noexcept {
    const auto column = world().column_of(point.x, point.z);
    if (!column)
        return 0;
    const auto* body = columns_.body_at(column->x, column->z);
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

bool world_ground::allowed(node cell) const noexcept { return has(cell) && (view_.areas == 0 || !refused(cell)); }

bool world_ground::refused(node cell) const noexcept {
    const auto* body = columns_.body_at(cell.x, cell.z);
    return !body || body->refused(body->surface_of(place_in_block(cell)), view_.areas).cell;
}

khaoz_nav_vector world_ground::feet(node cell) const noexcept { return feet(open(footing_at(cell), cell), cell); }

int32_t world_ground::level_count(khaoz_nav_vector point) const noexcept {
    const auto column = world().column_of(point.x, point.z);
    return column ? stand_count(column->x, column->z) : 0;
}

level_cell world_ground::on_level(khaoz_nav_vector point, int32_t rank) const noexcept {
    const auto column = world().column_of(point.x, point.z);
    if (!column || rank >= stand_count(column->x, column->z))
        return {{}, std::numeric_limits<float>::quiet_NaN()};
    const node cell{rank, column->x, column->z};
    return {cell, feet(cell).y};
}

bool world_ground::apart(node a, node b) const noexcept {
    const direction step{b.x - a.x, b.z - a.z};
    if (std::abs(step.x) > 1 || std::abs(step.z) > 1)
        return false;
    if (step.x == 0 && step.z == 0)
        return a.layer != b.layer;
    const auto from = open(footing_at(a), a);
    return !waits() && from.body->same_layer(from.surface, from.at, direction_to(step)) != b.layer;
}

bool world_ground::stair(node from, node to) const noexcept {
    const auto stand = open(footing_at(from), from);
    return !waits() && std::ranges::any_of(links(stand), [&](const auto& link) {
        return link.kind == KHAOZ_NAV_LINK_STAIR && target(from, link) == to;
    });
}

std::optional<node> world_ground::walked(node from, direction step) const noexcept {
    const auto stand = open({columns_.body_at(from.x, from.z), false}, from);
    if (waits())
        return std::nullopt;
    const auto to = direction_to(step);
    if ((unsigned{stand.body->steps(stand.surface)} >> to & 1u) != 0)
        return neighbour(stand, from, to);
    const auto rank = stand.body->same_layer(stand.surface, stand.at, to);
    if (rank == no_rank)
        return std::nullopt;
    const auto next = beside(from, to, rank);
    return stair(from, next) ? std::optional(next) : std::nullopt;
}

std::optional<node> world_ground::joined(node cell, direction step) const noexcept {
    const auto from = open(footing_at(cell), cell);
    if (waits())
        return std::nullopt;
    const int x = cell.x + step.x;
    const int z = cell.z + step.z;
    const auto to = direction_to(step);
    const auto back = direction_to({-step.x, -step.z});
    const auto stands = stand_count(x, z);
    if (const auto rank = from.body->same_layer(from.surface, from.at, to); rank != no_rank && rank < stands) {
        const auto next = beside(cell, to, rank);
        const auto there = open(footing_at(next), next);
        const unsigned out = from.body->steps(from.surface);
        const unsigned in = there.body->steps(there.surface);
        if (((out >> to | in >> back) & 1u) != 0)
            return next;
    }
    for (int32_t rank = 0; rank < stands; ++rank)
        if (const node next{rank, x, z}; stair(cell, next) || stair(next, cell))
            return next;
    return std::nullopt;
}

float world_ground::water_height(direction column) const noexcept {
    const auto* block = columns_.loaded_at(column.x, column.z);
    if (!block)
        return -std::numeric_limits<float>::infinity();
    const auto water = block->joined->facts->water();
    const auto index = static_cast<uint16_t>(column_index(in_block_of(column.x), in_block_of(column.z)));
    const auto at = std::ranges::lower_bound(water, index, {}, &water_facts::column);
    return at != water.end() && at->column == index ? at->height : -std::numeric_limits<float>::infinity();
}

uint32_t world_ground::area_of(node cell) const noexcept {
    const auto* there = world().find(block_of(cell.x, cell.z));
    if (!there)
        return no_component;
    const auto& body = there->bodies[view_.body];
    const auto surface = body.surface_of(place_in_block(cell));
    return world()
        .areas(view_.body)
        .area_of(static_cast<std::size_t>(there - world().blocks().data()), body.component(surface));
}

} // namespace khaoz::worlddata::nav
