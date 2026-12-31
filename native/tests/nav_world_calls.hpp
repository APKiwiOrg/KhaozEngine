#pragma once

#include "nav_answer_judge.hpp"
#include "nav_world_fixture.hpp"

#include <string>
#include <vector>

namespace nav_test {

/// What a caller needs to make a path world by itself.
struct world_input {
    nav::world_identity identity;
    std::vector<khaoz_nav_square_body> bodies;
    std::vector<khaoz_nav_world_square> squares;
    khaoz_nav_world_desc desc{};

    explicit world_input(const cut_pieces& pieces) : identity(identity_of(pieces)) {
        for (const auto& body : identity.bodies)
            bodies.push_back(described(body));
        for (const auto place : identity.squares)
            squares.push_back({place.x, place.z});
        const auto& [cell_size, origin_x, origin_z, edge] = identity.frame;
        desc.byte_size = sizeof(desc);
        desc.abi_version = khaoz_native_abi_version();
        desc.bodies = bodies.data();
        desc.squares = squares.data();
        desc.body_count = static_cast<uint32_t>(bodies.size());
        desc.square_count = static_cast<uint32_t>(squares.size());
        desc.rules = identity.rules;
        desc.cell_size = cell_size;
        desc.origin_x = origin_x;
        desc.origin_z = origin_z;
        desc.edge = {edge.min_x, edge.min_z, edge.max_x, edge.max_z};
    }
    /// Some blocks of a square, one bit for each.
    [[nodiscard]] khaoz_worldstore_token
    blocks(const cut_pieces& pieces, nav::block_place square, uint32_t chosen,
           decltype(&khaoz_nav_square_read) read_blocks = khaoz_nav_square_read) const {
        khaoz_nav_square_expected expected{};
        expected.byte_size = sizeof(expected);
        expected.abi_version = khaoz_native_abi_version();
        expected.bodies = bodies.data();
        expected.body_count = desc.body_count;
        expected.square_x = square.x;
        expected.square_z = square.z;
        expected.rules = desc.rules;
        expected.cell_size = desc.cell_size;
        expected.origin_x = desc.origin_x;
        expected.origin_z = desc.origin_z;
        expected.edge = desc.edge;
        std::vector<uint8_t> bytes;
        for (const auto byte : pieces.files.at(square))
            bytes.push_back(std::to_integer<uint8_t>(byte));
        khaoz_worldstore_token token = 0;
        khaoz_nav_refusal refusal{};
        REQUIRE(read_blocks(bytes.data(), bytes.size(), &expected, chosen, &token, &refusal) == KHAOZ_OK);
        REQUIRE(refusal.present == 0);
        return token;
    }
};

inline level_map strip() {
    level_map map(140, 5);
    map.fill(0, 0.0F);
    return map;
}

/// The calls of a path world, as they are linked in or from a library.
struct navigation_calls {
    decltype(&khaoz_nav_square_read) read_blocks = khaoz_nav_square_read;
    decltype(&khaoz_nav_blocks_release) release_blocks = khaoz_nav_blocks_release;
    decltype(&khaoz_nav_world_create) create_world = khaoz_nav_world_create;
    decltype(&khaoz_nav_world_change) change_world = khaoz_nav_world_change;
    decltype(&khaoz_nav_world_release) release_world = khaoz_nav_world_release;
    decltype(&khaoz_nav_search_create) create_search = khaoz_nav_search_create;
    decltype(&khaoz_nav_search_release) release_search = khaoz_nav_search_release;
    decltype(&khaoz_nav_world_path) find_path = khaoz_nav_world_path;
    decltype(&khaoz_nav_route_release) release_route = khaoz_nav_route_release;
    decltype(&khaoz_nav_drop_hold) hold_drop = khaoz_nav_drop_hold;
    decltype(&khaoz_nav_drop_release) release_drop = khaoz_nav_drop_release;
    decltype(&khaoz_nav_world_budget_create) create_budget = khaoz_nav_world_budget_create;
    decltype(&khaoz_nav_world_budget_counts) counts = khaoz_nav_world_budget_counts;
    decltype(&khaoz_nav_world_budget_drain) drain = khaoz_nav_world_budget_drain;
    decltype(&khaoz_nav_world_budget_release) release_budget = khaoz_nav_world_budget_release;
};

/// What a caller has not given back when it stops.
enum class left_behind : uint8_t { nothing, waiting_storage, holds };

/// Takes a block from a world while a search, a route and a drop hold it, and then releases them as far as asked.
void use_navigation(const navigation_calls& calls, bool own_budget, left_behind leaves);

} // namespace nav_test
