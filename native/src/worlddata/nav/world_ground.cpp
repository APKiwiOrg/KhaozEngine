#include "world_ground.hpp"
#include "footprint_geometry.hpp"
#include "search_topology.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <cstdlib>
#include <limits>

namespace khaoz::worlddata::nav {

bool rank_probe::step(const world_ground& ground, khaoz_nav_vector point) noexcept {
    rank_ = ground.nearest_rank(point);
    return true;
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

std::optional<node> world_ground::snapped(khaoz_nav_vector point, int32_t rank, bool inside) const noexcept {
    const auto column = world().column_of(point.x, point.z);
    if (!column)
        return std::nullopt;
    const node cell{rank, column->x, column->z};
    // A route can begin on the centre of the start's cell.
    return allowed(cell) && (!inside || supported({point, center(cell)})) ? std::optional(cell) : std::nullopt;
}

uint8_t world_ground::loaded_corner(stand_place at, node cell, unsigned exits) const noexcept {
    const int dx = at.x == 0 ? -1 : 1;
    const int dz = at.z == 0 ? -1 : 1;
    const auto corner = 1u << direction_to({dx, dz});
    if ((exits & corner) != 0 && (!columns_.loaded_at(cell.x + dx, cell.z) || !columns_.loaded_at(cell.x, cell.z + dz)))
        exits &= ~corner;
    return static_cast<uint8_t>(exits);
}

unsigned world_ground::touched_from(stand_place at) const noexcept {
    constexpr auto sides = [] {
        std::array<uint8_t, 16> result{};
        for (unsigned borders = 0; borders < result.size(); ++borders)
            for (std::size_t to = 0; to < directions.size(); ++to) {
                const auto [x, z] = directions[to];
                const unsigned needed = (x > 0 ? 1U : 0U) | (x < 0 ? 2U : 0U) | (z > 0 ? 4U : 0U) | (z < 0 ? 8U : 0U);
                if ((borders & needed) == needed)
                    result[borders] |= static_cast<uint8_t>(1U << to);
            }
        return result;
    }();
    // From the centre of its cell the body goes one cell, and its radius farther.
    const double reach = std::floor(columns_.body().radius / centers_.cell_size + 1.5);
    const int columns = reach < block_side ? static_cast<int>(reach) : block_side;
    const auto borders_near = [columns](int place) {
        return static_cast<unsigned>(place >= block_side - columns) | static_cast<unsigned>(place < columns) << 1U;
    };
    return sides[borders_near(at.x) | borders_near(at.z) << 2U];
}

bool world_ground::no_missing(khaoz_nav_segment line) const noexcept {
    const auto place = missing_under(world(), view_.body, line);
    // The answer then relies on that block being closed.
    return !place || columns_.loaded_at(place->x * block_side, place->z * block_side);
}

uint8_t world_ground::supported(node cell, unsigned exits) const noexcept {
    return open_exits(exits, false, [&](unsigned to) { return steps_clear(cell, beside(cell, to, no_rank)); });
}

uint8_t world_ground::first_steps(node cell, khaoz_nav_vector from, unsigned exits) const noexcept {
    for (unsigned ask = exits; ask != 0; ask &= ask - 1)
        if (const auto to = static_cast<unsigned>(std::countr_zero(ask));
            !supported({from, center(beside(cell, to, no_rank))}))
            exits &= ~(1U << to);
    return static_cast<uint8_t>(exits);
}

bool world_ground::lands(node cell, const link_row& link) const noexcept {
    return supported(
        on_ground_along({center(cell), center(target(cell, link))}, static_cast<incoming_edge>(link.kind + 1)));
}

bool world_ground::allowed(node cell) const noexcept {
    return has(cell) && (view_.areas == 0 || !refused(cell)) && accepted(cell);
}

bool world_ground::refused(node cell) const noexcept {
    const auto* body = columns_.body_at(cell.x, cell.z);
    return !body || body->refused(body->surface_of(place_in_block(cell)), view_.areas).cell;
}

khaoz_nav_vector world_ground::feet(node cell) const noexcept {
    const auto* body = columns_.body_at(cell.x, cell.z);
    const auto [x, z] = centers_.at(cell.x, cell.z);
    return {x, body ? body->resting(body->surface_of(place_in_block(cell))) : std::numeric_limits<float>::quiet_NaN(),
            z};
}

bool world_ground::observe(std::span<const area_part> parts) const noexcept {
    if (view_.reads && !view_.reads->fits(parts.size()))
        return false;
    for (const auto& part : parts)
        if (!columns_.loaded_at(part.place.x * block_side, part.place.z * block_side))
            return false;
    return true;
}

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
    return from.body && from.body->same_layer(from.surface, from.at, direction_to(step)) != b.layer;
}

bool world_ground::stair(node from, node to) const noexcept {
    const auto stand = open(footing_at(from), from);
    return stand.body &&
           std::ranges::any_of(
               links(stand),
               [&](const auto& link) { return link.kind == KHAOZ_NAV_LINK_STAIR && target(from, link) == to; }) &&
           steps_clear(from, to);
}

std::optional<node> world_ground::walked(node from, direction step) const noexcept {
    const auto stand = open(footing_at(from), from);
    if (!stand.body)
        return std::nullopt;
    const auto to = direction_to(step);
    if ((unsigned{stand.body->steps(stand.surface)} >> to & 1u) != 0) {
        const auto next = neighbour(stand, from, to);
        if ((block_of(next.x, next.z) != block_of(from.x, from.z) && !columns_.loaded_at(next.x, next.z)) ||
            !steps_clear(from, next))
            return std::nullopt;
        return next;
    }
    const auto rank = stand.body->same_layer(stand.surface, stand.at, to);
    if (rank == no_rank)
        return std::nullopt;
    const auto next = beside(from, to, rank);
    return stair(from, next) &&
                   (block_of(next.x, next.z) == block_of(from.x, from.z) || columns_.loaded_at(next.x, next.z))
               ? std::optional(next)
               : std::nullopt;
}

std::optional<node> world_ground::joined(node cell, direction step) const noexcept {
    const auto from = open(footing_at(cell), cell);
    if (!from.body)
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
    const auto water = block->facts->water();
    const auto index = static_cast<uint16_t>(column_index(in_block_of(column.x), in_block_of(column.z)));
    const auto at = std::ranges::lower_bound(water, index, {}, &water_facts::column);
    return at != water.end() && at->column == index ? at->height : -std::numeric_limits<float>::infinity();
}

area_part world_ground::area_of(node cell) const noexcept {
    const auto place = block_of(cell.x, cell.z);
    const auto* there = world().find(place);
    if (!there)
        return {place, not_loaded};
    const auto& body = there->bodies[view_.body];
    return {place, body.component(body.surface_of(place_in_block(cell)))};
}

} // namespace khaoz::worlddata::nav
