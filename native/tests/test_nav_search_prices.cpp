#include "nav_search_fixture.hpp"

#include <array>
#include <cmath>
#include <functional>
#include <limits>
#include <queue>
#include <random>
#include <utility>

using namespace khaoz::worlddata::nav;

namespace {

constexpr int side = 7;
constexpr int area = side * side;
constexpr std::array<direction, 8> offsets{{{1, 0}, {-1, 0}, {0, 1}, {0, -1}, {1, 1}, {1, -1}, {-1, 1}, {-1, -1}}};

int id(node cell) { return cell.layer * area + cell.z * side + cell.x; }
node position(int id) { return {id / area, id % side, id % area / side}; }
bool inside(int x, int z) { return x >= 0 && x < side && z >= 0 && z < side; }

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The start comes first, as in the search.
double dijkstra(const nav_test::search_map& map, node start, node goal, bool walk_only) {
    const auto infinity = std::numeric_limits<double>::infinity();
    std::vector<double> distance(map.layers.size() * area, infinity);
    using item = std::pair<double, int>;
    std::priority_queue<item, std::vector<item>, std::greater<>> pending;
    const auto relax = [&](int id, double price) {
        if (price < distance[static_cast<std::size_t>(id)]) {
            distance[static_cast<std::size_t>(id)] = price;
            pending.emplace(price, id);
        }
    };

    relax(id(start), 0.0);
    while (!pending.empty()) {
        const auto [price, current] = pending.top();
        pending.pop();
        if (price != distance[static_cast<std::size_t>(current)])
            continue;
        if (current == id(goal))
            return price;
        const auto [layer, x, z] = position(current);
        const auto index = static_cast<std::size_t>(layer);
        const auto cell_size = map.layers[index].cell_size;
        const auto exits = map.exits[index][map.index(x, z)];
        for (std::size_t d = 0; d < offsets.size(); ++d)
            if (exits & (1u << d)) {
                const auto [dx, dz] = offsets[d];
                const float edge = dx != 0 && dz != 0 ? cell_size * std::sqrt(2.0F) : cell_size;
                relax(id({layer, x + dx, z + dz}), price + edge);
            }
        for (const auto& edge : map.links)
            if (node{edge.from_layer, edge.from_x, edge.from_z} == node{layer, x, z} &&
                (!walk_only || edge.kind == KHAOZ_NAV_LINK_STAIR))
                relax(id({edge.to_layer, edge.to_x, edge.to_z}), price + edge.cost);
    }
    return infinity;
}

void random_edges(nav_test::search_map& map, std::mt19937& random) {
    for (auto& exits : map.exits)
        for (int z = 0; z < side; ++z)
            for (int x = 0; x < side; ++x)
                for (std::size_t direction = 0; direction < offsets.size(); ++direction) {
                    const auto [dx, dz] = offsets[direction];
                    if (inside(x + dx, z + dz) && random() % 3u != 0)
                        exits[map.index(x, z)] |= static_cast<uint8_t>(1u << direction);
                }
    const auto count = map.layers.size() * area;
    for (unsigned link = 0; link < 19; ++link) {
        const auto from = position(static_cast<int>(random() % count));
        const auto to = position(static_cast<int>(random() % count));
        const auto cost = static_cast<float>(random() % 29u) * 0.0175F;
        map.links.push_back(
            {from.layer, from.x, from.z, to.layer, to.x, to.z, cost, 0, static_cast<uint8_t>(link % 3), 0, {}});
    }
}

} // namespace

TEST_SUITE("nav_search_prices") {

    TEST_CASE("directed weighted searches agree with a Dijkstra reference across up to four layers") {
        // NOLINTNEXTLINE(bugprone-random-generator-seed): A fixed seed gives the same maps on every machine.
        std::mt19937 random(23534177);
        search_workspace workspace;
        ground_search search(workspace);
        std::size_t completed = 0;
        for (std::size_t trial = 0; trial < 40; ++trial) {
            CAPTURE(trial);
            nav_test::search_map input(side, side, 1 + trial % 4, 0.3F);
            random_edges(input, random);
            const auto map = input.make();
            const auto count = input.layers.size() * area;
            for (unsigned sample = 0; sample < 4; ++sample) {
                const auto from = position(static_cast<int>(random() % count));
                const auto to = position(static_cast<int>(random() % count));
                auto request = nav_test::question(map, from, to);
                request.walk_only = sample == 3;
                const auto result = nav_test::run(search, map, request);
                const auto expected = dijkstra(input, from, to, request.walk_only);
                if (std::isfinite(expected)) {
                    CHECK(result.status == search_status::complete);
                    CHECK(result.price == expected);
                    ++completed;
                } else {
                    CHECK(result.status != search_status::complete);
                }
            }
        }
        CHECK(completed > 0);
    }

    TEST_CASE("reach retains a tiny separation below the rounded coordinate difference") {
        search_goal goal{};
        goal.kind = goal_kind::reach_point;
        goal.target = {-1.0F, 0.5F, 0.0F};
        goal.range = 0x1p90F;
        goal.body_radius = 0.5F;
        goal.body_half_height = 0.5F;
        const khaoz_nav_vector feet{0x1p90F, 0.0F, 0.0F};
        CHECK_FALSE(reaches(goal, feet));
        goal.target.x = -0.5F;
        CHECK(reaches(goal, feet));
    }

    TEST_CASE("zero cell limit preserves the guarded map certificate and its work") {
        nav_test::search_map grid(3, 1);
        grid.baked = false;
        grid.clearance[0][1] = 0;
        const auto held = grid.make();
        search_workspace workspace;
        ground_search search(workspace);
        search.begin(held, nav_test::question(held, {0, 0, 0}, {0, 2, 0}, 0));
        CHECK(search.run() == 6);
        const auto answer = search.result();
        CHECK(answer.state == search_state::ready);
        CHECK(answer.status == search_status::unreachable);
        CHECK(answer.certified);
    }
}
