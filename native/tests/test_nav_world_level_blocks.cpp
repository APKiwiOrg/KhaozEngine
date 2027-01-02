#include "nav_level_world.hpp"
#include "nav_world_calls.hpp"

#include <algorithm>
#include <array>
#include <iterator>
#include <tuple>
#include <vector>

namespace {

namespace nav = nav_test::nav;
using nav_test::lacks;
using nav_test::level_map;
using nav_test::level_world;
using nav_test::map_leg;
using nav_test::no;
using nav_test::yes;
using nav_test::nav::node;

/// Two floors of one slope, so near each other that only the height at the feet tells them apart.
level_map near_slopes(float neighbour = 0.0F) {
    level_map map(16, 16, 2);
    map.radius = 0.2;
    map.body_height = 0.5;
    for (int z = 0; z < map.height; ++z)
        for (int x = 0; x < map.width; ++x)
            for (const std::size_t level : {0U, 1U})
                map.at({level, x, z}) =
                    0.19F * static_cast<float>(x + z) + 0.51F * static_cast<float>(level) + (x >= 8 ? neighbour : 0.0F);
    return map;
}

/// Blocks of one square that come to a path world one after the other.
class arriving_world {
  public:
    explicit arriving_world(const nav_test::cut_pieces& pieces) : pieces_(&pieces), input_(pieces) {
        khaoz_nav_refusal refusal{};
        REQUIRE(khaoz_nav_world_create(&input_.desc, &world_, &refusal) == KHAOZ_OK);
        REQUIRE(refusal.present == 0);
    }
    arriving_world(const arriving_world&) = delete;
    arriving_world& operator=(const arriving_world&) = delete;
    ~arriving_world() { static_cast<void>(khaoz_nav_world_release(world_)); }

    void add(nav::block_place block) const {
        const auto came = input_.blocks(*pieces_, {0, 0}, 1U << static_cast<unsigned>(block.z * 4 + block.x));
        khaoz_nav_refusal refusal{};
        REQUIRE(khaoz_nav_world_change(world_, &came, 1, nullptr, 0, &refusal) == KHAOZ_OK);
        REQUIRE(refusal.present == 0);
        CHECK(khaoz_nav_blocks_release(came) == KHAOZ_OK);
    }
    [[nodiscard]] std::vector<uint8_t> ask(std::span<const khaoz_nav_leg_body> bodies) const {
        std::vector<khaoz_nav_world_verdict> verdicts(bodies.size());
        REQUIRE(khaoz_nav_world_check_levels(world_, bodies.data(), static_cast<uint32_t>(bodies.size()),
                                             verdicts.data()) == KHAOZ_OK);
        std::vector<uint8_t> answers;
        std::ranges::transform(verdicts, std::back_inserter(answers), &khaoz_nav_world_verdict::verdict);
        return answers;
    }

  private:
    const nav_test::cut_pieces* pieces_;
    nav_test::world_input input_;
    khaoz_worldstore_token world_{};
};

/// Rests a body on both floors all over the middle of the map, on a leg of each.
std::vector<khaoz_nav_leg_body> bodies_on(const level_world& world) {
    std::vector<khaoz_nav_leg_body> bodies;
    for (int z = 5; z < 11; ++z)
        for (int x = 5; x < 11; ++x)
            for (const float off_x : {-0.12F, 0.0F, 0.12F})
                for (const float off_z : {-0.12F, 0.0F, 0.12F})
                    for (const int level : {0, 1}) {
                        auto feet = world.at((static_cast<float>(x) + 0.5F) * 0.25F + off_x, 0.0F,
                                             (static_cast<float>(z) + 0.5F) * 0.25F + off_z);
                        const khaoz_nav_rest_point point{feet.x, feet.z, world.stand({level, x, z})};
                        khaoz_nav_rest rest{};
                        REQUIRE(khaoz_nav_rest_heights(world.token(), &point, 1, &rest) == KHAOZ_OK);
                        feet.y = rest.height;
                        for (const int asked : {0, 1})
                            bodies.push_back(world.body({node{asked, 6, 7}, {asked, 9, 7}}, feet));
                    }
    return bodies;
}

} // namespace

TEST_SUITE("nav_world_levels") {

    TEST_CASE("the level of a body is the same for every order in which its blocks come") {
        using nav::block_place;
        const std::array placed{
            std::pair{nav::direction{56, 10}, std::vector{block_place{0, 0}, {1, 0}}},
            std::pair{nav::direction{56, 56}, std::vector{block_place{0, 0}, {0, 1}, {1, 0}, {1, 1}}}};
        for (const auto& [first, blocks] : placed) {
            const level_world whole(near_slopes(), first);
            const auto bodies = bodies_on(whole);
            std::vector<khaoz_nav_world_verdict> verdicts(bodies.size());
            REQUIRE(khaoz_nav_world_check_levels(whole.token(), bodies.data(), static_cast<uint32_t>(bodies.size()),
                                                 verdicts.data()) == KHAOZ_OK);
            for (std::size_t i = 0; i < bodies.size(); ++i)
                CHECK(verdicts[i].verdict == ((i / 2) % 2 == i % 2 ? yes : no));
            auto order = blocks;
            std::ranges::sort(order);
            do {
                const arriving_world world(whole.loaded().pieces);
                for (const auto block : order) {
                    world.add(block);
                    const auto answers = world.ask(bodies);
                    std::size_t other = 0, waiting = 0;
                    for (std::size_t i = 0; i < bodies.size(); ++i) {
                        waiting += static_cast<std::size_t>(answers[i] == lacks);
                        other += static_cast<std::size_t>(answers[i] != lacks && answers[i] != verdicts[i].verdict);
                    }
                    CHECK(other == 0);
                    CHECK((waiting == 0) == (block == order.back()));
                }
            } while (std::ranges::next_permutation(order).found);
        }
    }

    TEST_CASE("a changed neighbour block changes the level of a body beside it at once") {
        const nav::direction first{56, 10};
        const level_world world(near_slopes(), first);
        const level_world after(near_slopes(0.2F), first);
        // Almost in the corner the heights at rest on both floors follow the ones beside them.
        const map_leg upper{node{1, 6, 7}, {1, 7, 7}};
        const auto rests = [&](const level_world& in, int level) {
            const auto place = in.at(1.99F, 0.0F, 1.99F);
            const khaoz_nav_rest_point point{place.x, place.z, in.stand({level, 7, 7})};
            khaoz_nav_rest rest{};
            REQUIRE(khaoz_nav_rest_heights(in.token(), &point, 1, &rest) == KHAOZ_OK);
            return khaoz_nav_vector{place.x, rest.height, place.z};
        };
        auto feet = rests(world, 1);
        feet.y = (feet.y + rests(world, 0).y) * 0.5F + 0.03F;
        const auto higher = rests(after, 1);
        CHECK(world.ask(upper, feet).verdict == yes);
        const nav_test::world_input input(after.loaded().pieces);
        // Blocks of one square come from one file. That of the body says the same in both.
        const auto came = input.blocks(after.loaded().pieces, {0, 0}, 0xffffU);
        khaoz_nav_refusal refusal{};
        REQUIRE(khaoz_nav_world_change(world.token(), &came, 1, nullptr, 0, &refusal) == KHAOZ_OK);
        REQUIRE(refusal.present == 0);
        CHECK(khaoz_nav_blocks_release(came) == KHAOZ_OK);
        CHECK(world.ask(upper, higher).verdict == yes);
        CHECK(world.ask(upper, feet).verdict == no);
        const khaoz_nav_block_place gone{1, 0};
        world.change(std::span(&gone, 1));
        CHECK(world.ask(upper, feet).verdict == lacks);
    }

    TEST_CASE("a current route holds the blocks that the height at the feet beside it depends on") {
        for (const auto& [radius, first, x] :
             {std::tuple{0.3, nav::direction{0, 58}, 2.6F}, std::tuple{0.37, nav::direction{52, 58}, 2.885F}}) {
            CAPTURE(radius);
            level_map map(24, 12);
            map.radius = radius;
            for (int z = 0; z < map.height; ++z)
                for (int column = 0; column < map.width; ++column)
                    map.at({0, column, z}) = 0.1F * static_cast<float>(z);
            const level_world world(map, first);
            const auto from = world.loaded().feet({0, 2, 4});
            const auto to = world.loaded().feet({0, 10, 4});
            std::vector<khaoz_nav_block_place> spare;
            for (const auto& [place, facts] : world.loaded().pieces.blocks) {
                const nav_test::world_token other(world.loaded().pieces);
                const nav_test::kept_route route(other.value(), from, to, radius);
                const khaoz_nav_block_place gone{place.x, place.z};
                khaoz_nav_refusal refusal{};
                REQUIRE(khaoz_nav_world_change(other.value(), nullptr, 0, &gone, 1, &refusal) == KHAOZ_OK);
                if (route.current())
                    spare.push_back(gone);
            }
            const nav_test::kept_route route(world.token(), from, to, radius);
            REQUIRE(route.count() == 1);
            if (!spare.empty())
                world.change(spare);
            REQUIRE(route.current());
            const khaoz_nav_leg_body body{
                route.before(0), from.x, from.z, route.stands[0], world.at(x, 0.504F, 1.385F), 0, {}};
            khaoz_nav_world_verdict verdict{};
            REQUIRE(khaoz_nav_world_check_levels(world.token(), &body, 1, &verdict) == KHAOZ_OK);
            CHECK(verdict.verdict == yes);
        }
    }

    TEST_CASE("a drop that lands beside the block where it began answers from the one or two that it holds") {
        level_map cliff(40, 5, 2);
        for (int z = 0; z < cliff.height; ++z)
            for (int x = 0; x < cliff.width; ++x)
                cliff.at({x < 20 ? 1U : 0U, x, z}) = x < 20 ? 3.0F : 0.0F;
        cliff.link(KHAOZ_NAV_LINK_DROP, {1, 17, 2}, {0, 20, 2});
        cliff.radius = 0.1;
        const level_world world(cliff, {44, 20});
        const nav_test::kept_route route(world.token(), world.loaded().feet({1, 2, 2}), world.loaded().feet({0, 37, 2}),
                                         0.1);
        REQUIRE(route.count() == 3);
        REQUIRE(route.waypoints[1].kind == KHAOZ_NAV_WAYPOINT_DROP);
        const std::array blocks{khaoz_nav_block_place{1, 0}, khaoz_nav_block_place{0, 0}};
        const auto ask = [&](std::span<const khaoz_nav_block_place> held, float x, bool closed = false) {
            khaoz_worldstore_token drop = 0;
            REQUIRE(khaoz_nav_drop_hold(route.answer.route, held.data(), static_cast<uint32_t>(held.size()), &drop) ==
                    KHAOZ_OK);
            const khaoz_nav_leg_body landed{route.before(1),
                                            0.0F,
                                            0.0F,
                                            route.stands[1],
                                            world.at(x, 0.0F, 0.6F),
                                            static_cast<uint8_t>(closed),
                                            {}};
            khaoz_nav_world_verdict verdict{};
            REQUIRE(khaoz_nav_world_check_levels(drop, &landed, 1, &verdict) == KHAOZ_OK);
            CHECK(khaoz_nav_drop_release(drop) == KHAOZ_OK);
            return verdict.verdict;
        };
        // The landing lies in the first column of its block. Between its middle and the border the other one counts.
        for (const float x : {5.05F, 5.125F, 5.2F})
            CHECK(ask(blocks, x) == yes);
        const auto landing = std::span(blocks).first(1);
        CHECK(ask(landing, 5.05F) == lacks);
        CHECK(ask(landing, 5.05F, true) == yes);
        CHECK(ask(landing, 5.125F) == yes);
        CHECK(ask(landing, 5.2F) == yes);
    }
}
