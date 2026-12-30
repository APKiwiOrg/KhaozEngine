#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "worlddata/nav/block.hpp"
#include "worlddata/nav/block_walk.hpp"
#include "worlddata/nav/map_admission.hpp"
#include "worlddata/nav/map_cut.hpp"
#include "worlddata/nav/map_handles.hpp"
#include "worlddata/nav/piece_refusal.hpp"
#include "worlddata/nav/square_file.hpp"
#include "worldstore_tokens.hpp"

#include <algorithm>
#include <cmath>
#include <limits>
#include <utility>

namespace khaoz::worlddata::nav {
namespace {

using held_blocks = std::vector<std::shared_ptr<const block>>;
token_table<const held_blocks, token_kind::nav_blocks> tokens;

template <class Work> khaoz_status refusing(khaoz_nav_refusal& refusal, Work&& work) {
    try {
        return std::forward<Work>(work)();
    } catch (const piece_refused& refused) {
        refusal = refused.detail;
        return KHAOZ_OK;
    }
}

bool valid_bodies(const khaoz_nav_square_body* bodies, uint32_t count) noexcept {
    return count > 0 && count <= square_bodies_limit && valid_span(bodies, count) &&
           std::ranges::all_of(std::span(bodies, count), [](const auto& body) {
               return std::isfinite(body.numbers.radius) && body.numbers.checks_headroom <= 1 &&
                      std::ranges::all_of(body.numbers.reserved, [](auto byte) { return byte == 0; });
           });
}

bool valid_square(int32_t x, int32_t z) noexcept {
    const auto valid = [](int32_t at) { return at >= -farthest_square && at < farthest_square; };
    return valid(x) && valid(z);
}

bool valid_edge(const khaoz_nav_world_edge& edge) noexcept {
    return std::isfinite(edge.min_x) && std::isfinite(edge.min_z) && std::isfinite(edge.max_x) &&
           std::isfinite(edge.max_z) && edge.min_x < edge.max_x && edge.min_z < edge.max_z;
}

world_edge edge_of(const khaoz_nav_world_edge& edge) noexcept {
    return {edge.min_x, edge.min_z, edge.max_x, edge.max_z};
}

template <class T> bool apart(const T* rows, uint32_t count, std::span<const output_range> outputs) noexcept {
    const output_range input(rows, count);
    return input.valid &&
           std::ranges::none_of(outputs, [&](const output_range& output) { return output.intersects(input); });
}

// What a call reads must not lie where it writes, and is not touched before that is known.
bool readable(const khaoz_nav_square_desc& desc, std::span<const output_range> outputs) noexcept {
    return apart(desc.maps, desc.body_count, outputs) && apart(desc.bodies, desc.body_count, outputs) &&
           apart(desc.water, desc.water_count, outputs) &&
           std::ranges::all_of(outputs, [&](const auto& output) { return valid_columns(desc.ground, output); });
}

std::array<uint8_t, 32> source_of(const khaoz_nav_square_body& body) noexcept {
    std::array<uint8_t, 32> source{};
    std::ranges::copy(body.source, source.begin());
    return source;
}

khaoz_status cut_of(const khaoz_nav_square_desc& desc, std::optional<map_cut>& cut) {
    std::vector<cut_body> bodies;
    for (uint32_t i = 0; i < desc.body_count; ++i) {
        std::shared_ptr<const view> held;
        if (const auto status = acquire_view(desc.maps[i], held); status != KHAOZ_OK)
            return status;
        if (held->areas != 0 || held->owner->kind != map_kind::baked)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (!same_numbers(held->owner->body, desc.bodies[i].numbers))
            refuse_piece(KHAOZ_NAV_PIECE_REASON_BODY, {KHAOZ_NAV_PIECE_MAP, i});
        bodies.push_back({held->owner, source_of(desc.bodies[i])});
    }
    ground_columns ground{desc.ground};
    if (!ground.rows.starts) {
        const auto& own = bodies.front().owner->columns;
        ground.rows = {own.starts.data(), own.surfaces.data(), own.width, own.height,    own.min_x,
                       own.min_z,         own.max_x,           own.max_z, own.cell_size, 0};
    }
    const std::span water(desc.water, desc.water_count);
    const auto cells = static_cast<uint64_t>(ground.rows.width) * static_cast<uint64_t>(ground.rows.height);
    if (std::ranges::adjacent_find(water, [](const auto& a, const auto& b) { return a.column >= b.column; }) !=
            water.end() ||
        (!water.empty() && water.back().column >= cells))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    cut.emplace(ground, water, std::move(bodies), direction{desc.first_x, desc.first_z}, edge_of(desc.edge));
    return KHAOZ_OK;
}

void add_surfaces(const block& source, const block_body& body, uint32_t exclusions, khaoz_nav_block_surface* rows) {
    const auto place = source.place();
    for (int z = 0; z < block_side; ++z)
        for (int x = 0; x < block_side; ++x) {
            const auto [first, count] = body.columns().column(x, z);
            uint8_t rank = 0;
            for (uint32_t i = first; i < first + count; ++i) {
                const auto surface = body.columns().surface(i);
                khaoz_nav_block_surface row{};
                row.x = place.x * block_side + x;
                row.z = place.z * block_side + z;
                row.height = surface.height;
                row.headroom = surface.headroom;
                row.areas = surface.areas;
                row.resting = body.resting(i);
                if (body.stands(i)) {
                    const auto refused = body.refused(i, exclusions);
                    row.may_stand = 1;
                    row.rank = rank;
                    row.steps = body.steps(i);
                    row.refused = static_cast<uint8_t>(refused.cell);
                    row.refused_steps = refused.exits;
                    row.component = body.component(i);
                    for (std::size_t to = 0; to < directions.size(); ++to)
                        row.same_layer[to] = body.same_layer(i, {x, z, rank}, to);
                    ++rank;
                }
                *rows++ = row;
            }
        }
}

template <class Visit> void for_block_links(const block_body& body, Visit visit) {
    for (int z = 0; z < block_side; ++z)
        for (int x = 0; x < block_side; ++x)
            for (unsigned rank = 0; rank < body.stand_count(x, z); ++rank) {
                const stand_place at{x, z, static_cast<uint8_t>(rank)};
                for (const auto& link : body.links(body.surface_of(at)))
                    visit(at, link);
            }
}

void add_links(const block& source, const block_body& body, uint32_t exclusions, khaoz_nav_block_link* rows) {
    const auto place = source.place();
    for_block_links(body, [&](const stand_place& at, const block_link& link) {
        khaoz_nav_block_link row{};
        row.from_x = place.x * block_side + at.x;
        row.from_z = place.z * block_side + at.z;
        row.to_x = row.from_x + link.dx;
        row.to_z = row.from_z + link.dz;
        row.landing = link.landing;
        row.price = link.price;
        row.areas = link.areas;
        row.from_rank = at.rank;
        row.to_rank = link.rank;
        row.kind = link.kind;
        row.terrain = static_cast<uint8_t>(link.terrain);
        row.refused = static_cast<uint8_t>(body.refuses_link(link, exclusions));
        *rows++ = row;
    });
}

} // namespace
} // namespace khaoz::worlddata::nav

using namespace khaoz::worlddata::nav;

khaoz_status KHAOZ_CALL khaoz_nav_square_write(const khaoz_nav_square_desc* desc, uint8_t* bytes, uint64_t capacity,
                                               uint64_t* needed, khaoz_nav_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array outputs{output_range(needed), output_range(refusal),
                                 output_range(bytes, static_cast<std::size_t>(capacity))};
        const auto& [count, refused, output] = outputs;
        if (!needed || !refusal || !count.valid || !refused.valid || !output.valid || count.intersects(refused) ||
            output.intersects(count) || output.intersects(refused) || !apart(desc, 1, outputs))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto known = khaoz::worlddata::tiles::check_descriptor(desc);
        if (known == KHAOZ_OK && !readable(*desc, outputs))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        *needed = 0;
        *refusal = {};
        if (known != KHAOZ_OK)
            return known;
        if (desc->reserved != 0 || !valid_bodies(desc->bodies, desc->body_count) || !valid_edge(desc->edge) ||
            !valid_square(desc->square_x, desc->square_z))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        std::vector<std::byte> file;
        const auto status = refusing(*refusal, [&] {
            std::optional<map_cut> cut;
            const auto made = cut_of(*desc, cut);
            if (made == KHAOZ_OK)
                file = write_square(cut->square({desc->square_x, desc->square_z}, desc->rules));
            return made;
        });
        if (status != KHAOZ_OK || refusal->present != 0)
            return status;
        *needed = file.size();
        if (capacity < file.size())
            return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        std::ranges::transform(file, bytes, [](std::byte byte) { return std::to_integer<uint8_t>(byte); });
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_nav_square_read(const uint8_t* bytes, uint64_t count,
                                              const khaoz_nav_square_expected* expected, uint32_t chosen,
                                              khaoz_worldstore_token* blocks, khaoz_nav_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array outputs{output_range(blocks), output_range(refusal)};
        const auto& [token, refused] = outputs;
        const output_range content(bytes, static_cast<std::size_t>(count));
        if (!blocks || !refusal || !token.valid || !refused.valid || !content.valid || token.intersects(refused) ||
            content.intersects(token) || content.intersects(refused) || !apart(expected, 1, outputs))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto known = khaoz::worlddata::tiles::check_descriptor(expected);
        if (known == KHAOZ_OK && !apart(expected->bodies, expected->body_count, outputs))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        *blocks = 0;
        *refusal = {};
        if (known != KHAOZ_OK)
            return known;
        if (expected->reserved != 0 || !valid_bodies(expected->bodies, expected->body_count) || chosen == 0 ||
            chosen >> square_blocks != 0 || !valid_square(expected->square_x, expected->square_z) ||
            !valid_edge(expected->edge) || !(expected->cell_size > 0.0F))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        std::vector<body_identity> bodies;
        for (const auto& body : std::span(expected->bodies, expected->body_count))
            bodies.push_back({body.numbers, source_of(body)});
        const square_expected wanted{
            expected->square_x,
            expected->square_z,
            {expected->cell_size, expected->origin_x, expected->origin_z, edge_of(expected->edge)},
            expected->rules,
            bodies};
        const auto file = std::as_bytes(std::span(bytes, static_cast<std::size_t>(count)));
        return refusing(*refusal, [&] {
            const auto facts = read_square(file, wanted);
            auto made = std::make_shared<const held_blocks>(make_blocks(facts, chosen));
            return tokens.insert(std::move(made), *blocks);
        });
    });
}

khaoz_status KHAOZ_CALL khaoz_nav_blocks_release(khaoz_worldstore_token blocks) {
    return khaoz::abi::guard([&] { return tokens.erase(blocks); });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The C entry point preserves the public ABI signature.
khaoz_status KHAOZ_CALL khaoz_nav_blocks_facts(khaoz_worldstore_token blocks, uint32_t block, uint32_t body,
                                               uint32_t exclusions, khaoz_nav_block_rows* rows) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (const auto status = khaoz::worlddata::tiles::check_descriptor(rows); status != KHAOZ_OK)
            return status;
        const output_range own(rows), surfaces(rows->surfaces, rows->surface_capacity);
        const output_range links(rows->links, rows->link_capacity), water(rows->water, rows->water_capacity);
        if (!surfaces.valid || !links.valid || !water.valid || surfaces.intersects(own) || links.intersects(own) ||
            water.intersects(own) || surfaces.intersects(links) || surfaces.intersects(water) ||
            links.intersects(water))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        std::shared_ptr<const held_blocks> held;
        if (const auto status = tokens.acquire(blocks, held); status != KHAOZ_OK)
            return status;
        const auto found = std::ranges::find_if(*held, [&](const auto& entry) {
            const auto place = entry->place();
            const auto within = [](int32_t at) { return at - floored<square_side_blocks>(at) * square_side_blocks; };
            return static_cast<uint32_t>(within(place.z) * square_side_blocks + within(place.x)) == block;
        });
        if (found == held->end() || body >= (*found)->bodies().size())
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto& source = **found;
        const auto& chosen = source.bodies()[body];
        rows->surfaces_needed = static_cast<uint32_t>(chosen.columns().size());
        rows->water_needed = static_cast<uint32_t>(source.water().size());
        rows->links_needed = 0;
        for_block_links(chosen, [&](const stand_place&, const block_link&) { ++rows->links_needed; });
        if (rows->surface_capacity < rows->surfaces_needed || rows->link_capacity < rows->links_needed ||
            rows->water_capacity < rows->water_needed)
            return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        add_surfaces(source, chosen, exclusions, rows->surfaces);
        add_links(source, chosen, exclusions, rows->links);
        std::ranges::transform(source.water(), rows->water, [](const water_facts& entry) {
            return khaoz_nav_water{entry.column, entry.height, entry.areas};
        });
        return KHAOZ_OK;
    });
}
