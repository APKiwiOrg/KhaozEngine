#pragma once

#include "nav_test_fixture.hpp"
#include "worlddata/nav/route_handles.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <vector>

namespace nav_test {

inline constexpr float body_radius = 0.25F;

// Flat layers of one metre cells over a captured column grid. Cell transforms are the identity.
struct route_map {
    int width, height;
    std::vector<std::vector<float>> surfaces;
    std::vector<float> origins;
    std::size_t heightless{SIZE_MAX};
    std::vector<std::vector<uint16_t>> clearance;
    std::vector<uint32_t> starts;
    std::vector<khaoz_nav_surface> columns;
    std::vector<khaoz_nav_link> links;

    route_map(int width, int height, std::vector<float> floors = {0.0F})
        : width(width), height(height), surfaces(floors.size()), origins(floors.size()), clearance(floors.size()) {
        const auto cells = static_cast<std::size_t>(width) * static_cast<std::size_t>(height);
        for (std::size_t i = 0; i < floors.size(); ++i) {
            surfaces[i].assign(cells, floors[i]);
            clearance[i].assign(cells, 1);
        }
        starts.push_back(0);
        for (std::size_t cell = 0; cell < cells; ++cell) {
            for (const float floor : floors)
                columns.push_back({floor, 100.0F, 0});
            starts.push_back(static_cast<uint32_t>(columns.size()));
        }
    }

    [[nodiscard]] std::size_t index(int x, int z) const {
        return static_cast<std::size_t>(z) * static_cast<std::size_t>(width) + static_cast<std::size_t>(x);
    }
    void close(int x, int z, std::size_t layer = 0) { clearance[layer][index(x, z)] = 0; }
    void mark(int x, int z, uint32_t areas) { columns[starts[index(x, z)]].areas = areas; }
    [[nodiscard]] khaoz_nav_vector feet(int x, int z, std::size_t layer = 0) const {
        return {static_cast<float>(x) + 0.5F, surfaces[layer][index(x, z)], static_cast<float>(z) + 0.5F};
    }

    // Every open cell is accepted and leaves to each open neighbour whose corner is open.
    [[nodiscard]] std::vector<uint8_t> graph(std::size_t layer, bool exits) const {
        const auto open = [&](int x, int z) {
            return x >= 0 && x < width && z >= 0 && z < height && clearance[layer][index(x, z)] != 0;
        };
        std::vector<uint8_t> result;
        for (int z = 0; z < height; ++z)
            for (int x = 0; x < width; ++x) {
                unsigned bits = 0;
                for (std::size_t i = 0; i < khaoz::worlddata::nav::directions.size(); ++i) {
                    const auto [dx, dz] = khaoz::worlddata::nav::directions[i];
                    if (open(x, z) && open(x + dx, z + dz) && open(x + dx, z) && open(x, z + dz))
                        bits |= 1u << i;
                }
                result.push_back(exits ? static_cast<uint8_t>(bits) : static_cast<uint8_t>(open(x, z)));
            }
        return result;
    }

    [[nodiscard]] khaoz_worldstore_token create() const {
        std::vector<khaoz_nav_layer> layers;
        std::vector<std::vector<uint8_t>> accepted, exits;
        for (std::size_t i = 0; i < surfaces.size(); ++i) {
            const float floor = surfaces[i].front();
            accepted.push_back(graph(i, false));
            exits.push_back(graph(i, true));
            layers.push_back({width, height, 1.0F, origins[i], 0.0F, 0.0F, floor, floor, 1.0F, 0.0F, 1.0, 0.0,
                              clearance[i].data(), i == heightless ? nullptr : surfaces[i].data(), nullptr,
                              accepted.back().data(), exits.back().data()});
        }
        khaoz_nav_map_desc input{};
        input.byte_size = sizeof(input);
        input.abi_version = khaoz_native_abi_version();
        input.layers = layers.data();
        input.links = links.data();
        input.columns = {starts.data(),
                         columns.data(),
                         width,
                         height,
                         0.0F,
                         0.0F,
                         static_cast<float>(width),
                         static_cast<float>(height),
                         1.0F,
                         0};
        input.body = {body_radius, 1.8, 0.5, 0.4, 0, 0, 0, {}};
        input.layer_count = static_cast<uint32_t>(layers.size());
        input.link_count = static_cast<uint32_t>(links.size());
        khaoz_worldstore_token map = 0;
        REQUIRE(khaoz_nav_map_create(&input, &map) == KHAOZ_OK);
        return map;
    }
};

struct search_token {
    khaoz_worldstore_token value{};

    search_token() { REQUIRE(khaoz_nav_search_create(&value) == KHAOZ_OK); }
    search_token(const search_token&) = delete;
    search_token& operator=(const search_token&) = delete;
    ~search_token() { static_cast<void>(khaoz_nav_search_release(value)); }

    [[nodiscard]] std::shared_ptr<khaoz::worlddata::nav::route_query> hold() const {
        std::shared_ptr<khaoz::worlddata::nav::route_query> result;
        REQUIRE(khaoz::worlddata::nav::acquire_search(value, result) == KHAOZ_OK);
        return result;
    }
};

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): View then search, as the question declares them.
inline khaoz_nav_question point_question(khaoz_worldstore_token view, khaoz_worldstore_token search,
                                         khaoz_nav_vector from, khaoz_nav_vector to) {
    khaoz_nav_question question{};
    question.view = view;
    question.search = search;
    question.start = from;
    question.radius = body_radius;
    question.goal.kind = KHAOZ_NAV_GOAL_POINT;
    question.goal.anchor = to;
    question.cell_limit = 4096;
    question.straighten = 1;
    return question;
}

inline khaoz_nav_batch batch_of(const khaoz_nav_question* questions, khaoz_nav_answer* answers, uint32_t count,
                                khaoz_nav_waypoint* waypoints, uint32_t capacity) {
    khaoz_nav_batch batch{};
    batch.byte_size = sizeof(batch);
    batch.abi_version = khaoz_native_abi_version();
    batch.questions = questions;
    batch.answers = answers;
    batch.question_count = count;
    batch.waypoints = waypoints;
    batch.waypoint_capacity = capacity;
    return batch;
}

struct reply {
    khaoz_nav_answer answer{};
    std::vector<khaoz_nav_waypoint> route;
};

inline reply ask(const khaoz_nav_question& question, uint32_t capacity = 512) {
    reply result;
    result.route.resize(capacity);
    auto batch = batch_of(&question, &result.answer, 1, result.route.data(), capacity);
    REQUIRE(khaoz_nav_find_paths(&batch) == KHAOZ_OK);
    result.route.resize(result.answer.state == KHAOZ_NAV_STATE_READY ? result.answer.waypoint_count : 0);
    return result;
}

inline bool same_route(const std::vector<khaoz_nav_waypoint>& first, const std::vector<khaoz_nav_waypoint>& second) {
    return std::ranges::equal(first, second, [](const auto& a, const auto& b) {
        return a.x == b.x && a.z == b.z && a.layer == b.layer && a.kind == b.kind;
    });
}

inline bool same_answer(const reply& first, const reply& second) {
    const auto& a = first.answer;
    const auto& b = second.answer;
    return a.state == b.state && a.status == b.status && a.price == b.price && a.expanded_cells == b.expanded_cells &&
           a.raw_waypoint_count == b.raw_waypoint_count && a.straightened == b.straightened &&
           a.certified == b.certified && same_route(first.route, second.route);
}

} // namespace nav_test
