#include "nav_answer_judge.hpp"
#include "nav_world_fixture.hpp"

#include <array>
#include <cmath>
#include <memory>
#include <optional>

using nav_test::level_map;
using nav_test::nav::direction;
using nav_test::nav::node;

namespace {

namespace nav = nav_test::nav;

/// Asks one path world for heights and follows a body over it.
class resting_world {
  public:
    explicit resting_world(const level_map& map, direction first = {0, 0}, std::vector<khaoz_nav_water> water = {})
        : held_(map, first), water_(std::move(water)) {
        const auto rows = map.capture(true);
        held_.whole.ground = rows.columns;
        held_.whole.water = water_;
        world_ = std::make_unique<nav_test::world_token>(nav_test::cut_and_read(held_.whole));
        first_ = first;
        cell_ = map.cell;
        corner_ = {rows.columns.min_x, rows.columns.min_z};
    }

    [[nodiscard]] khaoz_nav_rest near_stand(node stand, float x, float z) {
        const khaoz_nav_rest_point point{corner_.x + x, corner_.z + z, stand_of(stand)};
        khaoz_nav_rest found{};
        REQUIRE(khaoz_nav_rest_heights(world_->value(), &point, 1, &found) == KHAOZ_OK);
        return found;
    }
    [[nodiscard]] khaoz_nav_rest at(float x, float y, float z, bool& admitted, uint32_t areas = 0) {
        const khaoz_nav_vector point{corner_.x + x, y, corner_.z + z};
        khaoz_nav_rest found{};
        uint8_t flag = 7;
        REQUIRE(khaoz_nav_find_rests(world_->view(areas), &point, 1, &found, &flag) == KHAOZ_OK);
        admitted = flag == 1;
        return found;
    }
    /// The largest change of the height for one millimetre of a straight way, or nothing when it leaves the ground.
    [[nodiscard]] std::optional<float> steepest(node from, nav::ground_point to) {
        const nav::ground_point start{(static_cast<float>(from.x) + 0.5F) * cell_,
                                      (static_cast<float>(from.z) + 0.5F) * cell_};
        const float length = std::hypot(to.x - start.x, to.z - start.z);
        const int steps = static_cast<int>(length * 1000.0F);
        auto last = near_stand(from, start.x, start.z);
        float most = 0.0F;
        for (int i = 1; i <= steps; ++i) {
            const float part = static_cast<float>(i) / static_cast<float>(steps);
            const khaoz_nav_rest_point point{corner_.x + start.x + (to.x - start.x) * part,
                                             corner_.z + start.z + (to.z - start.z) * part, last.stand};
            khaoz_nav_rest next{};
            REQUIRE(khaoz_nav_rest_heights(world_->value(), &point, 1, &next) == KHAOZ_OK);
            if (next.state != KHAOZ_NAV_REST_FOUND)
                return std::nullopt;
            most = std::max(most, std::abs(next.height - last.height));
            last = next;
        }
        return most;
    }
    [[nodiscard]] khaoz_nav_stand stand_of(node cell) const {
        return {cell.x + first_.x, cell.z + first_.z, static_cast<uint32_t>(cell.layer)};
    }
    [[nodiscard]] khaoz_worldstore_token token() const { return world_->value(); }

  private:
    nav_test::held_map held_;
    std::vector<khaoz_nav_water> water_;
    std::unique_ptr<nav_test::world_token> world_;
    direction first_{};
    float cell_{};
    nav::ground_point corner_{};
};

constexpr std::array<direction, 3> places{{{0, 0}, {60, 60}, {-68, 252}}};

} // namespace

TEST_SUITE("nav_world_rest") {

    TEST_CASE("on a slope a body rests on the stored height at each centre and on the plane between them") {
        level_map map(10, 10);
        for (int z = 0; z < 10; ++z)
            for (int x = 0; x < 10; ++x)
                map.at({0, x, z}) = 0.07F * static_cast<float>(x) - 0.03F * static_cast<float>(z);
        for (const auto first : places) {
            CAPTURE(first.x);
            resting_world world(map, first);
            for (const auto& [x, z] : {std::pair{3, 3}, std::pair{4, 3}, std::pair{7, 5}}) {
                const auto found = world.near_stand({0, x, z}, (static_cast<float>(x) + 0.5F) * 0.25F,
                                                    (static_cast<float>(z) + 0.5F) * 0.25F);
                CHECK(nav_test::same_bits(found.height, map.at({0, x, z})));
                CHECK(found.state == KHAOZ_NAV_REST_FOUND);
            }
            for (const auto& [x, z] : {std::pair{0.8F, 0.9F}, std::pair{1.0F, 1.0F}, std::pair{1.24F, 1.26F}}) {
                const node stand{0, static_cast<int>(x * 4.0F), static_cast<int>(z * 4.0F)};
                const float plane = 0.07F * (x * 4.0F - 0.5F) - 0.03F * (z * 4.0F - 0.5F);
                CHECK(std::abs(world.near_stand(stand, x, z).height - plane) < 1e-5F);
            }
            // 7 cm for each column is 0.28 mm for a millimetre, and the way goes over borders and corners.
            const auto steepest = world.steepest({0, 1, 1}, {2.2F, 2.0F});
            CHECK(steepest.value_or(1.0F) < 0.0004F);
        }
    }

    TEST_CASE("a wall, a drop and the edge of a footbridge have no part in the height beside them") {
        const auto bridge = nav_test::footbridge();
        for (const auto first : {direction{0, 0}, direction{52, 60}, direction{-6, 59}}) {
            CAPTURE(first.x);
            resting_world world(bridge, first);
            for (const float z : {1.001F, 1.125F, 1.249F}) {
                // On the deck, up to its edges, and on the ground below it.
                CHECK(world.near_stand({1, 11, 4}, 2.80F, z).height == 3.0F);
                CHECK(world.near_stand({0, 11, 4}, 2.80F, z).height == 0.0F);
                CHECK(world.near_stand({0, 11, 3}, 2.80F, z - 0.25F).height == 0.0F);
            }
            // The way up leads over the stair at the foot of the ramp and never jumps.
            const auto up = world.steepest({0, 0, 4}, {3.1F, 1.125F});
            CHECK(up.value_or(1.0F) < 0.0017F);
            // Nothing joins the ground with the deck over it, and beside the ramp no step leads up.
            CHECK(world.near_stand({0, 11, 3}, 2.80F, 1.10F).stand.rank == 0);
            CHECK(world.near_stand({0, 4, 3}, 1.125F, 1.10F).state == KHAOZ_NAV_REST_NONE);
        }
        level_map ledge(8, 8);
        for (int z = 0; z < 8; ++z)
            for (int x = 0; x < 8; ++x)
                ledge.at({0, x, z}) = x < 4 ? 0.0F : 0.6F;
        resting_world world(ledge, {60, 60});
        CHECK(world.near_stand({0, 3, 3}, 0.9999F, 0.99F).height == 0.0F);
        CHECK(world.near_stand({0, 4, 3}, 1.0001F, 0.99F).height == 0.6F);
        CHECK(world.near_stand({0, 3, 3}, 1.0001F, 0.99F).state == KHAOZ_NAV_REST_NONE);
    }

    TEST_CASE("around a missing corner the joined cells agree, so the way past it does not jump") {
        // Three steps of a stair turn around a hole, and a wall closes the way back to the first one.
        level_map map(6, 6);
        map.at({0, 2, 2}) = 0.0F;
        map.at({0, 3, 2}) = 0.3F;
        map.at({0, 3, 3}) = 0.6F;
        for (const auto first : places) {
            CAPTURE(first.x);
            resting_world world(map, first);
            const float own = world.near_stand({0, 2, 2}, 0.7499F, 0.7499F).height;
            const float beside = world.near_stand({0, 3, 2}, 0.7501F, 0.7499F).height;
            const float last = world.near_stand({0, 3, 3}, 0.7501F, 0.7501F).height;
            CHECK(own == doctest::Approx(0.3F).epsilon(0.01));
            CHECK(beside == doctest::Approx(0.3F).epsilon(0.01));
            CHECK(last == doctest::Approx(0.3F).epsilon(0.01));
            const auto past = world.steepest({0, 2, 2}, {0.80F, 0.74F});
            CHECK(past.value_or(1.0F) < 0.005F);
        }
        // A stair that leads up only still joins its two ends.
        level_map one_way(6, 3, 2);
        one_way.at({0, 2, 1}) = 0.0F;
        one_way.at({1, 3, 1}) = 0.3F;
        one_way.link(KHAOZ_NAV_LINK_STAIR, {0, 2, 1}, {1, 3, 1});
        resting_world stair(one_way, {61, 63});
        CHECK(stair.near_stand({0, 2, 1}, 0.7499F, 0.375F).height == doctest::Approx(0.15F).epsilon(0.01));
        CHECK(stair.near_stand({0, 3, 1}, 0.7501F, 0.375F).height == doctest::Approx(0.15F).epsilon(0.01));
        map.at({0, 2, 3}) = 0.9F;
        resting_world closed(map, {61, 61});
        // The fourth cell is joined over the other two, but not with the first one.
        CHECK(closed.near_stand({0, 2, 2}, 0.625F, 0.7499F).height == 0.0F);
        CHECK(closed.near_stand({0, 2, 3}, 0.625F, 0.7501F).height == 0.9F);
    }

    TEST_CASE("a body that goes on to the next column finds its rank there") {
        level_map map(12, 6, 2);
        map.fill(0, 0.0F);
        for (int z = 0; z < 6; ++z)
            for (int x = 6; x < 12; ++x)
                map.at({1, x, z}) = -3.0F;
        for (const auto first : places) {
            resting_world world(map, first);
            const auto over = world.near_stand({0, 5, 2}, 1.51F, 0.6F);
            CHECK(over.state == KHAOZ_NAV_REST_FOUND);
            CHECK(over.stand.x == first.x + 6);
            CHECK(over.stand.rank == 1);
            CHECK(over.height == 0.0F);
            const auto diagonal = world.near_stand({0, 5, 2}, 1.51F, 0.76F);
            CHECK(diagonal.stand.z == first.z + 3);
            CHECK(diagonal.stand.rank == 1);
            CHECK(world.near_stand({0, 6, 2}, 1.49F, 0.6F).state == KHAOZ_NAV_REST_NONE);
            CHECK(world.near_stand({0, 4, 2}, 1.51F, 0.6F).state == KHAOZ_NAV_REST_NONE);
            CHECK(world.near_stand({2, 6, 2}, 1.51F, 0.6F).state == KHAOZ_NAV_REST_NONE);
            CHECK(world.near_stand({0, 5, 2}, NAN, 0.6F).state == KHAOZ_NAV_REST_NONE);
        }
    }

    TEST_CASE("the water is as deep as it stands over the feet") {
        auto map = nav_test::footbridge();
        for (int z = 0; z < 9; ++z)
            for (int x = 10; x < 14; ++x)
                map.at({0, x, z}) = -0.1F * static_cast<float>(std::min(x - 9, 14 - x));
        std::vector<khaoz_nav_water> water;
        for (int z = 0; z < 9; ++z)
            for (int x = 10; x < 14; ++x)
                water.push_back({static_cast<uint32_t>(z * 24 + x), -0.05F, 2});
        for (const auto first : {direction{0, 0}, direction{52, 60}}) {
            resting_world world(map, first, water);
            const auto depth = [&](node stand, float x, float z) { return world.near_stand(stand, x, z).water_depth; };
            CHECK(depth({0, 11, 4}, 2.875F, 1.125F) == doctest::Approx(0.15F));
            CHECK(depth({0, 11, 4}, 2.76F, 1.125F) < 0.13F);
            CHECK(depth({1, 11, 4}, 2.875F, 1.125F) == 0.0F);
            CHECK(depth({0, 9, 1}, 2.375F, 0.375F) == 0.0F);
            CHECK(depth({0, 9, 1}, 2.49F, 0.375F) == 0.0F);
        }
    }

    TEST_CASE("a point in the world finds the level nearest to its height and whether the body fits there") {
        auto map = nav_test::footbridge();
        map.areas[{16, 7}] = 8;
        for (const auto first : {direction{0, 0}, direction{52, 60}}) {
            resting_world world(map, first);
            bool admitted = false;
            const auto low = world.at(2.875F, 0.9F, 1.125F, admitted);
            CHECK(low.stand.rank == 0);
            CHECK(low.height == 0.0F);
            CHECK(admitted);
            const auto high = world.at(2.875F, 1.6F, 1.125F, admitted);
            CHECK(high.stand.rank == 1);
            CHECK(high.height == 3.0F);
            CHECK_FALSE(admitted);
            CHECK(world.at(2.875F, 1.5F, 1.125F, admitted).stand.rank == 0);
            CHECK(world.at(4.125F, 0.0F, 1.875F, admitted, 8).state == KHAOZ_NAV_REST_FOUND);
            CHECK_FALSE(admitted);
            CHECK(world.at(4.125F, 0.0F, 1.875F, admitted).state == KHAOZ_NAV_REST_FOUND);
            CHECK(admitted);
            const auto outside = world.at(-1.0F, 0.0F, 1.0F, admitted);
            CHECK(outside.state == KHAOZ_NAV_REST_NONE);
            CHECK(outside.stand.rank == KHAOZ_NAV_NO_RANK);
            CHECK_FALSE(admitted);
        }
    }

    TEST_CASE("a step and a stair into one column choose distinct ranks without headroom checks") {
        level_map map(6, 4, 2);
        map.at({0, 2, 1}) = 0.0F;
        map.at({0, 3, 1}) = 0.0F;
        map.at({1, 3, 1}) = 0.35F;
        map.stair({0, 2, 1}, {1, 3, 1});
        resting_world world(map, {61, 62});

        const auto along_step = world.near_stand({0, 2, 1}, 0.75F, 0.375F);
        const auto along_stair = world.near_stand({1, 3, 1}, 0.75F, 0.375F);
        REQUIRE(along_step.state == KHAOZ_NAV_REST_FOUND);
        REQUIRE(along_stair.state == KHAOZ_NAV_REST_FOUND);
        CHECK(along_step.stand.rank == 0);
        CHECK(along_stair.stand.rank == 1);
        CHECK(along_step.height == 0.0F);
        CHECK(along_stair.height == doctest::Approx(0.175F));
    }

    TEST_CASE("a block stores how far a body can rest from the height in the middle of the column of a stand") {
        auto bridge = nav_test::footbridge();
        bridge.lift = 0.03F;
        // From the first of these the corner between them lies one and a half steps down.
        bridge.at({0, 16, 1}) = 1.17F;
        bridge.at({0, 17, 1}) = 0.78F;
        bridge.at({0, 17, 2}) = 0.39F;
        for (int x = 0; x < bridge.width; ++x)
            for (int z = 6; z < bridge.height; ++z)
                bridge.at({0, x, z}) = 0.2F * static_cast<float>(x) - 0.15F * static_cast<float>(z);
        const nav_test::loaded_world loaded(bridge, {52, 60});
        const nav_test::world_token world(loaded.pieces);
        const auto centers = loaded.world->centers();
        std::size_t inside = 0, tilted = 0;
        for (const auto& row : loaded.world->blocks()) {
            const auto& body = row.bodies[0];
            for (int z = 0; z < nav::block_side; ++z)
                for (int x = 0; x < nav::block_side; ++x)
                    for (unsigned rank = 0; rank < body.stand_count(x, z); ++rank) {
                        const auto surface = body.surface_of({x, z, static_cast<uint8_t>(rank)});
                        const float spread = body.spread(surface, {x, z});
                        if (x == 0 || z == 0 || x == nav::block_side - 1 || z == nav::block_side - 1) {
                            CHECK(std::isinf(spread));
                            continue;
                        }
                        const khaoz_nav_stand stand{row.place.x * nav::block_side + x,
                                                    row.place.z * nav::block_side + z, rank};
                        const auto [middle_x, middle_z] = centers.at(stand.x, stand.z);
                        float farthest = 0.0F;
                        for (const float off_z : {-0.12499F, -0.06F, 0.0F, 0.06F, 0.12499F})
                            for (const float off_x : {-0.12499F, -0.06F, 0.0F, 0.06F, 0.12499F}) {
                                const khaoz_nav_rest_point point{middle_x + off_x, middle_z + off_z, stand};
                                khaoz_nav_rest rest{};
                                REQUIRE(khaoz_nav_rest_heights(world.value(), &point, 1, &rest) == KHAOZ_OK);
                                REQUIRE(rest.stand.rank == rank);
                                farthest = std::max(farthest, std::abs(rest.height - body.resting(surface)));
                            }
                        CAPTURE(stand.x);
                        CAPTURE(stand.z);
                        CHECK(spread >= farthest);
                        CHECK(spread <= farthest + 0.001F);
                        ++inside;
                        tilted += static_cast<std::size_t>(farthest > 0.0F);
                    }
        }
        CHECK(inside > 100);
        CHECK(tilted > 50);
        // What it takes is part of the storage that the limit of a server counts.
        level_map ground(nav::block_side, nav::block_side);
        ground.fill(0, 0.0F);
        const nav_test::loaded_world level(ground);
        for (int z = 0; z < ground.height; ++z)
            for (int x = 0; x < ground.width; ++x)
                ground.at({0, x, z}) = 0.1F * static_cast<float>(x);
        const nav_test::loaded_world sloping(ground);
        const auto bytes = [](const nav_test::loaded_world& of) {
            return of.pieces.blocks.begin()->second->storage_bytes();
        };
        CHECK(bytes(sloping) == bytes(level) + nav::block_columns * sizeof(float));
    }
}
