#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "nav_piece_input.hpp"
#include "worlddata/nav/ground_handles.hpp"
#include "worlddata/nav/path_world_store.hpp"
#include "worlddata/nav/rest_height.hpp"
#include "worlddata/nav/route_query.hpp"
#include "worldstore_tokens.hpp"

namespace khaoz::worlddata::nav {
namespace {

struct live_view {
    std::shared_ptr<path_world_store> stream;
    uint32_t body, areas;
};

token_table<const live_view, token_kind::nav_world> worlds;
token_table<world_budget, token_kind::nav_budget> budgets;
token_table<route_hold, token_kind::nav_route> routes;
token_table<const world_hold, token_kind::nav_drop> drops;

khaoz_status store_world(live_view view, khaoz_worldstore_token& token) {
    return worlds.insert(std::make_shared<const live_view>(std::move(view)), token);
}

std::shared_ptr<world_budget> default_budget() {
    static const auto budget = std::make_shared<world_budget>(default_old_block_bytes);
    return budget;
}

/// The budget of a token, or the shared one for zero.
khaoz_status acquire_budget(khaoz_worldstore_token token, std::shared_ptr<world_budget>& held) {
    if (token != 0)
        return budgets.acquire(token, held);
    held = default_budget();
    return KHAOZ_OK;
}

khaoz_status collect(const khaoz_worldstore_token* tokens, uint32_t count, held_blocks& blocks) {
    for (const auto token : std::span(tokens, count)) {
        std::shared_ptr<const held_blocks> held;
        if (const auto status = acquire_blocks(token, held); status != KHAOZ_OK)
            return status;
        blocks.insert(blocks.end(), held->begin(), held->end());
    }
    return KHAOZ_OK;
}

world_identity identity_of(const khaoz_nav_world_desc& desc) {
    world_identity identity{{desc.cell_size, desc.origin_x, desc.origin_z, edge_of(desc.edge)},
                            desc.rules,
                            identities_of(desc.bodies, desc.body_count),
                            {}};
    for (const auto& square : std::span(desc.squares, desc.square_count))
        identity.squares.push_back({square.x, square.z});
    return identity;
}

/// Whether a token and a refusal can be written, and where.
struct world_outputs {
    std::array<output_range, 2> ranges;
    bool valid;

    world_outputs(const khaoz_worldstore_token* token, const khaoz_nav_refusal* refusal) noexcept
        : ranges{output_range(token), output_range(refusal)},
          valid(token && refusal && ranges[0].valid && ranges[1].valid && !ranges[0].intersects(ranges[1])) {}
};

khaoz_nav_rest row_of(const std::optional<rest>& found, khaoz_nav_block_need missing) noexcept {
    if (!found)
        return {{0, 0, KHAOZ_NAV_NO_RANK},
                0.0F,
                0.0F,
                missing.present ? uint32_t{KHAOZ_NAV_REST_BLOCK} : uint32_t{KHAOZ_NAV_REST_NONE},
                missing.block};
    const auto [rank, x, z] = found->stand;
    return {{x, z, static_cast<uint32_t>(rank)}, found->height, found->water_depth, KHAOZ_NAV_REST_FOUND, {}};
}

bool disjoint(output_range a, output_range b) noexcept { return a.valid && b.valid && !a.intersects(b); }

} // namespace

khaoz_status acquire_world(khaoz_worldstore_token token, world_view& held, const std::shared_ptr<route_query>& search,
                           bool resume) {
    std::shared_ptr<const live_view> live;
    if (const auto status = worlds.acquire(token, live); status != KHAOZ_OK)
        return status;
    const auto* previous = resume && search ? &search->held_world() : nullptr;
    held = live->stream->select(live->body, live->areas, search, previous);
    return KHAOZ_OK;
}

khaoz_status acquire_drop(khaoz_worldstore_token token, std::shared_ptr<const world_hold>& held) {
    return drops.acquire(token, held);
}

khaoz_status store_route(std::shared_ptr<world_hold> held, khaoz_worldstore_token& token) {
    return held ? routes.insert(std::make_shared<route_hold>(std::move(held)), token) : KHAOZ_OK;
}
} // namespace khaoz::worlddata::nav

using namespace khaoz::worlddata::nav;

khaoz_status KHAOZ_CALL khaoz_nav_world_create(const khaoz_nav_world_desc* desc, khaoz_worldstore_token* world,
                                               khaoz_nav_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const world_outputs outputs(world, refusal);
        if (!outputs.valid || !apart(desc, 1, outputs.ranges))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto known = khaoz::worlddata::tiles::check_descriptor(desc);
        if (known == KHAOZ_OK && (!apart(desc->bodies, desc->body_count, outputs.ranges) ||
                                  !apart(desc->squares, desc->square_count, outputs.ranges) ||
                                  !apart(desc->blocks, desc->block_count, outputs.ranges)))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        *world = 0;
        *refusal = {};
        if (known != KHAOZ_OK)
            return known;
        if (desc->reserved != 0 || !valid_bodies(desc->bodies, desc->body_count) ||
            !std::ranges::all_of(std::span(desc->bodies, desc->body_count), valid_body,
                                 &khaoz_nav_square_body::numbers))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        held_blocks blocks;
        if (const auto status = collect(desc->blocks, desc->block_count, blocks); status != KHAOZ_OK)
            return status;
        std::shared_ptr<world_budget> budget;
        if (const auto status = acquire_budget(desc->budget, budget); status != KHAOZ_OK)
            return status;
        return refusing(*refusal, [&] {
            auto made = path_world::create(identity_of(*desc), budget->retirement());
            if (!blocks.empty())
                made = made->with(blocks, {}, budget->retirement());
            return store_world({std::make_shared<path_world_store>(std::move(budget), std::move(made)), 0, 0}, *world);
        });
    });
}

khaoz_status KHAOZ_CALL khaoz_nav_world_change(khaoz_worldstore_token world, const khaoz_worldstore_token* blocks,
                                               uint32_t count, const khaoz_nav_block_place* remove,
                                               uint32_t remove_count, khaoz_nav_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array outputs{output_range(refusal)};
        if (!valid_span(refusal, 1) || !apart(blocks, count, outputs) || !apart(remove, remove_count, outputs))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        *refusal = {};
        std::shared_ptr<const live_view> held;
        if (const auto status = worlds.acquire(world, held); status != KHAOZ_OK)
            return status;
        held_blocks added;
        if (const auto status = collect(blocks, count, added); status != KHAOZ_OK)
            return status;
        std::vector<block_place> removed;
        removed.reserve(remove_count);
        for (const auto place : std::span(remove, remove_count))
            removed.push_back({place.x, place.z});
        const auto status = refusing(*refusal, [&] {
            if (!held->stream->change(added, removed))
                refuse_piece(KHAOZ_NAV_PIECE_REASON_OLD_BLOCKS, {KHAOZ_NAV_PIECE_BLOCKS});
            return KHAOZ_OK;
        });
        held->stream->drain();
        return status;
    });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The C entry point preserves the public ABI signature.
khaoz_status KHAOZ_CALL khaoz_nav_world_view(khaoz_worldstore_token world, uint32_t body, uint32_t areas,
                                             khaoz_worldstore_token* view) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (!valid_span(view, 1))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        *view = 0;
        std::shared_ptr<const live_view> held;
        if (const auto status = worlds.acquire(world, held); status != KHAOZ_OK)
            return status;
        if (body >= held->stream->current()->identity().bodies.size())
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        return store_world({held->stream, body, held->areas | areas}, *view);
    });
}

khaoz_status KHAOZ_CALL khaoz_nav_world_release(khaoz_worldstore_token world) {
    return khaoz::abi::guard([&] { return khaoz::worlddata::nav::worlds.erase(world); });
}

khaoz_status KHAOZ_CALL khaoz_nav_rest_heights(khaoz_worldstore_token world, const khaoz_nav_rest_point* points,
                                               uint32_t count, khaoz_nav_rest* rests) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (!disjoint(output_range(rests, count), output_range(points, count)))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        world_view held;
        if (const auto status = acquire_world(world, held); status != KHAOZ_OK)
            return status;
        const world_ground ground(held);
        for (uint32_t i = 0; i < count; ++i) {
            const auto& [x, z, stand] = points[i];
            ground.ask_again();
            const auto found = stand.rank < KHAOZ_NAV_NO_RANK
                                   ? rest_near(ground, {static_cast<int32_t>(stand.rank), stand.x, stand.z}, {x, z})
                                   : std::nullopt;
            rests[i] = row_of(found, need(ground));
        }
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_nav_find_rests(khaoz_worldstore_token world, const khaoz_nav_vector* points,
                                             uint32_t count, khaoz_nav_rest* rests, uint8_t* admitted) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const output_range rows(rests, count);
        const output_range flags(admitted, count);
        const output_range input(points, count);
        if (!disjoint(rows, input) || !disjoint(flags, input) || !disjoint(rows, flags))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        world_view held;
        if (const auto status = acquire_world(world, held); status != KHAOZ_OK)
            return status;
        const world_ground ground(held);
        for (uint32_t i = 0; i < count; ++i) {
            const auto& [x, y, z] = points[i];
            ground.ask_again();
            const auto found = std::isfinite(y) ? rest_at(ground, points[i]) : std::nullopt;
            const bool stands = found && admits(ground, {x, found->height, z});
            admitted[i] = verdict(ground, stands);
            // The footprint can reach into a block that is not loaded, where the height does not.
            rests[i] = row_of(ground.waits() ? std::nullopt : found, need(ground));
        }
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_nav_world_budget_create(uint64_t bytes, khaoz_worldstore_token* budget) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (!valid_span(budget, 1))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        *budget = 0;
        return budgets.insert(std::make_shared<world_budget>(bytes), *budget);
    });
}

khaoz_status KHAOZ_CALL khaoz_nav_world_budget_counts(khaoz_worldstore_token budget, khaoz_nav_old_blocks* counts) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (!valid_span(counts, 1))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        std::shared_ptr<world_budget> held;
        if (const auto status = acquire_budget(budget, held); status != KHAOZ_OK)
            return status;
        const auto found = held->counts();
        *counts = {found.bytes, found.blocks,          found.searches,      found.routes,
                   found.drops, found.waiting_changes, found.deferred_bytes};
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_nav_world_budget_drain(khaoz_worldstore_token budget) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        std::shared_ptr<world_budget> held;
        if (const auto status = acquire_budget(budget, held); status != KHAOZ_OK)
            return status;
        held->drain();
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_nav_world_budget_release(khaoz_worldstore_token budget) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        std::shared_ptr<world_budget> held;
        if (const auto status = budgets.acquire(budget, held); status != KHAOZ_OK)
            return status;
        if (const auto status = budgets.erase(budget); status != KHAOZ_OK)
            return status;
        held->drain();
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_nav_route_step(khaoz_worldstore_token route, uint8_t* newest) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (!valid_span(newest, 1))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        std::shared_ptr<route_hold> held;
        if (const auto status = routes.acquire(route, held); status != KHAOZ_OK)
            return status;
        *newest = static_cast<uint8_t>(held->newest());
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_nav_route_release(khaoz_worldstore_token route) {
    return khaoz::abi::guard([&] { return routes.erase(route); });
}

khaoz_status KHAOZ_CALL khaoz_nav_drop_hold(khaoz_worldstore_token route, const khaoz_nav_block_place* places,
                                            uint32_t count, khaoz_worldstore_token* drop) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array outputs{output_range(drop)};
        if (!valid_span(drop, 1) || count == 0 || count > 2 || !apart(places, count, outputs))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        *drop = 0;
        std::shared_ptr<route_hold> held;
        if (const auto status = routes.acquire(route, held); status != KHAOZ_OK)
            return status;
        std::array<block_place, 2> picked{};
        for (uint32_t i = 0; i < count; ++i)
            picked[i] = {places[i].x, places[i].z};
        auto keeping = held->drop(std::span(picked).first(count));
        if (!keeping)
            return KHAOZ_OK;
        return *keeping ? drops.insert(std::move(*keeping), *drop) : KHAOZ_ERROR_INVALID_ARGUMENT;
    });
}

khaoz_status KHAOZ_CALL khaoz_nav_drop_release(khaoz_worldstore_token drop) {
    return khaoz::abi::guard([&] { return drops.erase(drop); });
}
