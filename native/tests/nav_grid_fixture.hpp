#pragma once

#include "nav_route_fixture.hpp"

#include <cmath>

namespace nav_test {

using khaoz::worlddata::nav::node;

struct frame {
    float cell_size{1.0F}, origin_x{}, origin_z{}, yaw{};
};

// A map without columns, plain until decide() gives it a graph. Every cell starts open and far from a wall.
struct grid_map {
    struct grid {
        int width, height;
        frame placed;
        std::vector<uint16_t> clearance;
        std::vector<float> heights;
        std::vector<uint8_t> accepted, exits;
    };
    std::vector<grid> grids;
    std::vector<khaoz_nav_link> links;
    double radius{};

    // NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Width comes first, as in NavGrid.
    std::size_t add(int width, int height, frame placed = {}, float floor = 0.0F) {
        const auto cells = static_cast<std::size_t>(width) * static_cast<std::size_t>(height);
        grids.push_back(
            {width, height, placed, std::vector<uint16_t>(cells, 100), std::vector<float>(cells, floor), {}, {}});
        return grids.size() - 1;
    }
    [[nodiscard]] std::size_t index(int x, int z, std::size_t layer = 0) const {
        return static_cast<std::size_t>(z) * static_cast<std::size_t>(grids[layer].width) + static_cast<std::size_t>(x);
    }
    void set(int x, int z, uint16_t clearance, std::size_t layer = 0) {
        grids[layer].clearance[index(x, z, layer)] = clearance;
    }
    void close(int x, int z, std::size_t layer = 0) { set(x, z, 0, layer); }
    // The graph accepts every cell and gives the same exits to each.
    void decide(uint8_t exits) {
        for (auto& grid : grids) {
            grid.accepted.assign(grid.clearance.size(), 1);
            grid.exits.assign(grid.clearance.size(), exits);
        }
    }
    void join(node from, node to, float cost, khaoz_nav_link_kind kind) {
        links.push_back({from.layer, from.x, from.z, to.layer, to.x, to.z, cost, 0, static_cast<uint8_t>(kind), 0, {}});
    }

    [[nodiscard]] khaoz_status create(khaoz_worldstore_token& map) const {
        std::vector<khaoz_nav_layer> layers;
        for (const auto& grid : grids) {
            const auto& at = grid.placed;
            const float floor = grid.heights.empty() ? 0.0F : grid.heights.front();
            layers.push_back({grid.width, grid.height, at.cell_size, at.origin_x, at.origin_z, at.yaw, floor - 0.5F,
                              floor + 0.5F, std::cos(at.yaw), std::sin(at.yaw), std::cos(static_cast<double>(at.yaw)),
                              std::sin(static_cast<double>(at.yaw)), grid.clearance.data(),
                              grid.heights.empty() ? nullptr : grid.heights.data(), nullptr,
                              grid.accepted.empty() ? nullptr : grid.accepted.data(),
                              grid.exits.empty() ? nullptr : grid.exits.data()});
        }
        khaoz_nav_map_desc input{};
        input.byte_size = sizeof(input);
        input.abi_version = khaoz_native_abi_version();
        input.layers = layers.data();
        input.links = links.data();
        input.body.radius = radius;
        input.layer_count = static_cast<uint32_t>(layers.size());
        input.link_count = static_cast<uint32_t>(links.size());
        return khaoz_nav_map_create(&input, &map);
    }
};

struct start_answer {
    khaoz_nav_cell cell{};
    bool found{};
};

// A map with its view and one search.
struct grid_world {
    token view;
    search_token search;

    explicit grid_world(const grid_map& map) { REQUIRE(map.create(view.value) == KHAOZ_OK); }

    [[nodiscard]] khaoz_nav_question to(khaoz_nav_vector from, khaoz_nav_vector goal, float snap_radius = 0.0F,
                                        float radius = 0.0F) const {
        auto question = point_question(view.value, search.value, from, goal);
        question.radius = radius;
        question.snap_radius = snap_radius;
        question.straighten = 0;
        return question;
    }
    [[nodiscard]] start_answer start(khaoz_nav_vector feet, float snap_radius, float radius = 0.0F) const {
        start_answer result;
        uint8_t admitted = 9;
        REQUIRE(khaoz_nav_find_starts(view.value, &feet, 1, radius, snap_radius, &result.cell, &admitted) == KHAOZ_OK);
        REQUIRE(admitted == static_cast<uint8_t>(result.cell.layer >= 0));
        result.found = admitted != 0;
        return result;
    }
};

struct stop {
    float x, z;
    int32_t layer;
    uint32_t kind;
};

inline void check_route(const reply& actual, khaoz_nav_status status, const std::vector<stop>& expected) {
    REQUIRE(actual.answer.state == KHAOZ_NAV_STATE_READY);
    CHECK(actual.answer.status == status);
    REQUIRE(actual.route.size() == expected.size());
    for (std::size_t i = 0; i < expected.size(); ++i) {
        CAPTURE(i);
        CHECK(actual.route[i].x == expected[i].x);
        CHECK(actual.route[i].z == expected[i].z);
        CHECK(actual.route[i].layer == expected[i].layer);
        CHECK(actual.route[i].kind == expected[i].kind);
    }
}

} // namespace nav_test
