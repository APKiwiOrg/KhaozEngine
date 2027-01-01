#include "common/fp_scope.hpp"
#include "khaoz/khaoz_tiles.h"
#include "tiles_held_view.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_walk_fixture.hpp"
#include "worlddata/tiles/pick_cut.hpp"
#include "worlddata/tiles/pick_objects.hpp"
#include "worlddata/tiles/pick_surface.hpp"
#include "worlddata/tiles/walk_rows.hpp"
#include "worldstore_checks.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <iterator>
#include <limits>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace {
using namespace khaoz::worlddata::tiles;
using namespace khaoz::test::walk;
namespace test = khaoz::test;
using test::all_zero;

constexpr region_coord home{0, 0};
constexpr vec3 down{0.F, -1.F, 0.F};
constexpr float unbounded = std::numeric_limits<float>::infinity();
constexpr float not_a_number = std::numeric_limits<float>::quiet_NaN();
constexpr khaoz_tiles_pick_region home_region{{0, 0}, 1};
/// The local box of a one tile body, two metres high.
constexpr vec3 body_low{-.5F, 0.F, -.5F}, body_high{.5F, 2.F, .5F};

region_object placed(std::int64_t id, const std::string& key, tile_coord tile) {
    auto object = test::stored_object(key, tile);
    object.id = id;
    return object;
}

khaoz_tiles_pick_box box_of(const vec3& low, const vec3& high, bool cut = false) {
    return {{low.x, low.y, low.z}, {high.x, high.y, high.z}, 1, static_cast<std::uint8_t>(cut ? 1 : 0), {}};
}

/// Bodies of the one tile archetype "body" on level ground.
test::product_input bodies(std::vector<region_object> objects) {
    return test::catalog_world({level(home, 0, std::move(objects))}, {walkable(std::string("body"), {1, 1}, {})});
}

/// The rectangle that covers one tile at the given height.
khaoz_tiles_pick_water pool(std::int32_t x, std::int32_t z, float surface_y) {
    return {static_cast<float>(x) + .5F, -static_cast<float>(z) - .5F, surface_y, .5F, .5F};
}

/// Cuts from one metre to four, over the tiles 0 to 1023 of both axes.
struct wide_cut {
    std::array<std::uint8_t, 4> texels{0, 1, 0, 4};

    [[nodiscard]] khaoz_tiles_pick_cut field() const {
        return {texels.data(), 4, 1, 0., 0., 0., 0.F, -1024.F, 1.F / 1024.F, 0.F, 1.F};
    }
};

/// One published world and the questions that a pick asks about it.
class pick_world {
  public:
    explicit pick_world(const test::product_input& input)
        : world_(document_.publish(input)), view_(product_view_of(*world_.snapshot, product_need::catalog)) {}

    [[nodiscard]] ray_hit surface(const ray_request& ray, const scene_pick_inputs& scene) const {
        product_outcome failure;
        const auto hit = pick_surface(scope_, view_, walk_reach(scope_, *view_.catalog, 1.F), ray, scene, failure);
        CHECK_FALSE(failure.failed());
        return hit;
    }

    [[nodiscard]] std::vector<khaoz_tiles_pick_object_slot> candidates(const ray_request& ray,
                                                                       product_outcome& failure) const {
        std::vector<khaoz_tiles_pick_object_slot> found(16);
        found.resize(pick_object_candidates(scope_, view_, ray, found, failure));
        return found;
    }

    /// Hands over one box for each archetype, in the order in which the search meets them.
    [[nodiscard]] std::vector<object_pick_hit> objects(const ray_request& ray, const khaoz_tiles_pick_cut* cut,
                                                       const std::vector<khaoz_tiles_pick_box>& boxes,
                                                       product_outcome& failure) const {
        const auto found = candidates(ray, failure);
        REQUIRE_FALSE(failure.failed());
        for (const auto& candidate : found)
            REQUIRE(candidate.archetype < boxes.size());
        return pick_objects(scope_, view_, ray, cut, {found, boxes}, failure);
    }

    [[nodiscard]] std::vector<object_pick_hit> bodies_on(const ray_request& ray) const {
        product_outcome failure;
        auto hits = objects(ray, nullptr, {box_of(body_low, body_high)}, failure);
        CHECK_FALSE(failure.failed());
        return hits;
    }

  private:
    khaoz::fp::FpScope scope_;
    test::product_document document_;
    test::product_publication world_;
    product_view view_;
};
} // namespace

TEST_SUITE("tiles_pick") {
    TEST_CASE("PreparedWaterClampsItsEdgeUntilDrawnGroundTiesIt") {
        auto input = test::empty_world();
        auto body = test::empty_region({0, 0});
        body.planes.front().underlay.emplace(4096);
        test::set_tile(body.planes.front().underlay, 3 * 64 + 4, 9);
        input.residents.push_back(std::move(body));
        test::product_document document;
        const auto world = document.publish(input);
        const khaoz::fp::FpScope scope;
        product_outcome failure;
        const auto view = product_view_of(*world.snapshot, product_need::world);
        const ray_request ray{0, {4.F, 3.F, -3.5F}, {0.F, -1.F, 0.F}, 10.F};
        std::array water{khaoz_tiles_pick_water{3.5F, -3.5F, .25F, .5F, .5F}};
        std::array regions{khaoz_tiles_pick_region{{0, 0}, 1}};
        const scene_pick_inputs scene{regions, water, nullptr, {}, {}};

        const auto near = pick_surface(scope, view, -1, ray, scene, failure);
        REQUIRE(near.found);
        CHECK(near.tile.x == 3);
        CHECK(near.tile.z == 3);
        CHECK(near.distance_metres == 2.75F);

        water.front().surface_y = 0.F;
        const auto tied = pick_surface(scope, view, -1, ray, scene, failure);
        REQUIRE(tied.found);
        CHECK(tied.tile.x == 4);
        CHECK(tied.tile.z == 3);
        CHECK(tied.distance_metres == 3.F);

        regions.front().has_ground_mesh = 0;
        const auto without_mesh = pick_surface(scope, view, -1, ray, scene, failure);
        REQUIRE(without_mesh.found);
        CHECK(without_mesh.tile.x == 3);
        CHECK(without_mesh.distance_metres == 3.F);
        CHECK_FALSE(failure.failed());
    }

    TEST_CASE("CutLeavesAtTheFirstRepresentedPositionOutsideItsHeightSpan") {
        const khaoz::fp::FpScope scope;
        const std::array<std::uint8_t, 4> texels{0, 5, 0, 8};
        const khaoz_tiles_pick_cut cut{texels.data(), 4, 1, 8192., 8192., -8192., 0.F, 0.F, 1.F, 0.F, 1.F};
        const vec3 start{8192.5F, 8197.F, -8191.5F}, direction{0.F, 1.F, 0.F};
        REQUIRE(pick_cut_contains(scope, cut, start));

        const auto visible = pick_first_uncut(scope, cut, start, direction, {0.F, 6.F});
        const float edge = visible.value_or(std::numeric_limits<float>::infinity());
        REQUIRE(std::isfinite(edge));
        const float previous = std::nextafter(edge, -std::numeric_limits<float>::infinity());
        CHECK(pick_cut_contains(scope, cut, {start.x, start.y + previous, start.z}));
        CHECK_FALSE(pick_cut_contains(scope, cut, {start.x, start.y + edge, start.z}));
    }

    TEST_CASE("TiedWaterTakesTheLowerTileAndADeckBeatsIt") {
        const pick_world world(test::catalog_world({level(home, 0, {placed(1, "deck", {4, 3, 0})})},
                                                   {walkable(std::string("deck"), {1, 1}, slots{deck(0.F)})}));
        const std::array regions{home_region};
        const ray_request on_x{0, {4.F, 3.F, -3.5F}, down, 10.F}, on_z{0, {3.5F, 3.F, -4.F}, down, 10.F};
        for (const bool reversed : {false, true}) {
            CAPTURE(reversed);
            std::array beside{pool(3, 3, 0.F), pool(4, 3, 0.F)}, above{pool(3, 3, 0.F), pool(3, 4, 0.F)};
            if (reversed) {
                std::ranges::reverse(beside);
                std::ranges::reverse(above);
            }
            const auto lower_x = world.surface(on_x, {{}, beside, nullptr, {}, {}});
            CHECK((lower_x.found && lower_x.tile.x == 3 && lower_x.tile.z == 3));
            const auto lower_z = world.surface(on_z, {{}, above, nullptr, {}, {}});
            CHECK((lower_z.found && lower_z.tile.x == 3 && lower_z.tile.z == 3));
            const auto planks = world.surface(on_x, {regions, beside, nullptr, {}, {}});
            CHECK((planks.found && planks.tile.x == 4 && planks.distance_metres == lower_x.distance_metres));
        }
    }

    TEST_CASE("AGroundRayOnAnEdgeReadsOnlyTheTileThatOwnsIt") {
        const auto grass = [](region_coord key) {
            auto body = level(key, 0, {});
            body.planes.front().underlay.emplace(4096, std::uint16_t{9});
            return body;
        };
        const pick_world world(test::catalog_world({grass(home), grass({1, 0})}));
        const std::array west{home_region}, east{khaoz_tiles_pick_region{{1, 0}, 1}};
        const ray_request upright{0, {64.F, 2.F, -4.5F}, down, 10.F};
        const ray_request along{0, {62.5F, 2.F, -4.F}, {1.F, -1.F, 0.F}, 10.F};
        for (const auto& ray : {upright, along}) {
            CAPTURE(ray.direction.x);
            CHECK_FALSE(world.surface(ray, {west, {}, nullptr, {}, {}}).found);
            const auto hit = world.surface(ray, {east, {}, nullptr, {}, {}});
            CHECK((hit.found && hit.tile.x == 64 && hit.tile.z == 4));
        }
    }

    TEST_CASE("PicksGroundAndObjectsInANegativeRegion") {
        constexpr region_coord region{-1, -1};
        auto body = level(region, 100, {placed(9, "body", {-54, -54, 0})});
        body.planes.front().underlay.emplace(4096, std::uint16_t{9});
        const pick_world world(test::catalog_world({std::move(body)}, {walkable(std::string("body"), {1, 1}, {})}));
        const std::array regions{khaoz_tiles_pick_region{{-1, -1}, 1}};
        constexpr ray_request ray{0, {-53.5F, 5.F, 53.5F}, down, 10.F};

        const auto ground = world.surface(ray, {regions, {}, nullptr, {}, {}});
        REQUIRE(ground.found);
        CHECK((ground.tile.x == -54 && ground.tile.z == -54 && ground.distance_metres == 4.F));
        CHECK((ground.point.x == -53.5F && ground.point.y == 1.F && ground.point.z == 53.5F));

        const std::array water{pool(-54, -54, 2.F)};
        const auto shore = world.surface({0, {-53.F, 5.F, 53.F}, down, 10.F}, {regions, water, nullptr, {}, {}});
        CHECK((shore.found && shore.tile.x == -54 && shore.tile.z == -54 && shore.distance_metres == 3.F));

        const auto objects = world.bodies_on(ray);
        REQUIRE(objects.size() == 1);
        CHECK((objects.front().id == 9 && objects.front().distance == 2.F));
    }

    TEST_CASE("BoxesHoldTheirFacesAndTiesTakeTheLowerId") {
        const pick_world world(bodies({placed(9, "body", {10, 10, 0}), placed(5, "body", {11, 10, 0})}));
        ray_request shared{0, {11.F, 5.F, -10.5F}, down, 10.F};
        const auto both = world.bodies_on(shared);
        REQUIRE(both.size() == 2);
        CHECK((both.at(0).id == 5 && both.at(1).id == 9));
        CHECK((both.at(0).distance == 3.F && both.at(1).distance == 3.F));
        CHECK_FALSE((both.at(0).starts_inside || both.at(1).starts_inside));

        shared.max_metres = 3.F;
        CHECK(world.bodies_on(shared).empty());

        const ray_request beyond{0, {std::nextafter(11.F, unbounded), 1.F, -10.5F}, down, 10.F};
        const auto one = world.bodies_on(beyond);
        REQUIRE(one.size() == 1);
        CHECK((one.front().id == 5 && one.front().distance == 0.F && one.front().starts_inside));
    }

    TEST_CASE("CandidatesKeepRegionOrderInsideThePaddedShadow") {
        auto input =
            test::catalog_world({level({0, 1}, 0, {placed(3, "body", {60, 69, 0}), placed(12, "body", {60, 70, 0})}, 2),
                                 level({1, 0}, 0, {placed(11, "post", {70, 60, 0}), placed(2, "post", {69, 60, 0})}, 2),
                                 level(home, 0,
                                       {placed(10, "body", {51, 60, 0}), placed(13, "body", {60, 60, 1}),
                                        placed(14, "ghost", {60, 60, 0}), placed(1, "body", {52, 60, 0})},
                                       2)},
                                {walkable(std::string("post"), {1, 1}, {}), walkable(std::string("body"), {1, 1}, {})});
        const pick_world world(input);
        product_outcome failure;
        const auto found = world.candidates({0, {60.5F, 5.F, -60.5F}, down, 10.F}, failure);
        REQUIRE_FALSE(failure.failed());
        std::vector<std::int64_t> ids;
        std::vector<std::uint32_t> archetypes;
        std::ranges::transform(found, std::back_inserter(ids), &khaoz_tiles_pick_object_slot::object_id);
        std::ranges::transform(found, std::back_inserter(archetypes), &khaoz_tiles_pick_object_slot::archetype);
        CHECK((ids == std::vector<std::int64_t>{1, 2, 3}));
        // Both keys stand at the same place of the texts of their region.
        CHECK((archetypes == std::vector<std::uint32_t>{0, 1, 0}));

        CHECK(world.candidates({0, {0x1p31F, 5.F, 0.F}, down, 10.F}, failure).empty());
        CHECK(failure.kind == KHAOZ_TILES_OUTCOME_INVALID_OPERATION);
    }

    TEST_CASE("EachObjectIsHitInTheBoxOfItsArchetypeAndInItsOwnTurn") {
        const auto turned = [](std::int64_t id, const std::string& key, tile_coord tile, std::int32_t rotation) {
            auto object = placed(id, key, tile);
            object.rotation = rotation;
            return object;
        };
        auto skewed = walkable(std::string("skew"), {1, 1}, {});
        skewed.yaw_offset_degrees = 45.F;
        const pick_world world(test::catalog_world(
            {level(home, 0,
                   {turned(1, "arm", {10, 10, 0}, 0), turned(2, "arm", {10, 10, 0}, 1),
                    turned(3, "skew", {15, 10, 0}, 0), turned(4, "skew", {15, 10, 0}, 1),
                    turned(5, "arm", {10, 15, 0}, 5), placed(6, "bare", {11, 10, 0}), placed(7, "arm", {65, 10, 0})})},
            {walkable(std::string("arm"), {1, 1}, {}), std::move(skewed), walkable(std::string("bare"), {1, 1}, {})}));
        const vec3 low{-.25F, 0.F, -.25F};
        auto unknown = box_of({-9.F, 0.F, -9.F}, {9.F, 9.F, 9.F});
        unknown.found = 0;
        const std::vector boxes{box_of(low, {2.25F, 2.F, .25F}), box_of(low, {2.25F, 3.F, .25F}), unknown};

        struct sight {
            float x, z;
            std::int64_t id;
            std::string_view archetype;
            float distance;
        };
        const std::array sights{sight{12.F, -10.5F, 1, "arm", 8.F},  sight{10.5F, -9.F, 2, "arm", 8.F},
                                sight{16.5F, -9.5F, 3, "skew", 7.F}, sight{14.5F, -9.5F, 4, "skew", 7.F},
                                sight{10.5F, -14.F, 5, "arm", 8.F},  sight{67.F, -10.5F, 7, "arm", 8.F}};
        for (const auto& at : sights) {
            CAPTURE(at.id);
            product_outcome failure;
            const ray_request ray{0, {at.x, 10.F, at.z}, down, 20.F};
            const auto hits = world.objects(ray, nullptr, boxes, failure);
            CHECK_FALSE(failure.failed());
            REQUIRE(hits.size() == 1);
            const auto& hit = hits.front();
            CHECK((hit.id == at.id && hit.distance == at.distance));
            const auto candidate = world.candidates(ray, failure).at(hit.candidate);
            CHECK(candidate.object_id == at.id);
            CHECK(boxes.at(candidate.archetype).high.y == (at.archetype == "skew" ? 3.F : 2.F));
            // The last object is listed by the region beside its tile.
            CHECK((hit.region == region_coord{at.x < 64.F ? 0 : 1, 0}));
        }
    }

    TEST_CASE("AMarkedBoxIsHitWhereItsCutEndsAndAListedDeckLetsTheRayThrough") {
        // The key is stored as UTF-8 and listed as UTF-16.
        const std::string key("w\xC3\xA9ll");
        const std::vector<std::uint16_t> units{'w', 0xE9, 'l', 'l'};
        const pick_world world(test::catalog_world({level(home, 0, {placed(1, key, {10, 10, 0})})},
                                                   {walkable(key, {1, 1}, slots{deck(2.F)})}));
        const wide_cut open;
        const auto field = open.field();
        ray_request ray{0, {10.5F, 10.F, -10.5F}, down, 20.F};
        const auto distance = [&](const khaoz_tiles_pick_cut* cut, bool marked) {
            product_outcome failure;
            const auto hits = world.objects(ray, cut, {box_of(body_low, {.5F, 3.F, .5F}, marked)}, failure);
            CHECK_FALSE(failure.failed());
            return hits.empty() ? unbounded : hits.front().distance;
        };
        CHECK(distance(&field, true) == std::nextafter(9.F, unbounded));
        CHECK(distance(&field, false) == 7.F);
        CHECK(distance(nullptr, true) == 7.F);
        ray.max_metres = 9.F;
        CHECK(distance(&field, true) == unbounded);

        const std::array regions{home_region};
        const std::array listed{khaoz_tiles_pick_text_range{0, 4}}, shorter{khaoz_tiles_pick_text_range{0, 3}};
        CHECK_FALSE(world.surface(ray, {regions, {}, &field, listed, units}).found);
        CHECK(world.surface(ray, {regions, {}, &field, shorter, units}).distance_metres == 8.F);
        CHECK(world.surface(ray, {regions, {}, nullptr, listed, units}).distance_metres == 8.F);
    }

    TEST_CASE("ACutRefusesASegmentThatIsNotFinite") {
        const pick_world world(bodies({placed(1, "body", {3, 3, 0})}));
        const wide_cut open;
        auto field = open.field();
        // An endless upright ray searches around tile zero.
        const ray_request endless{0, {3.5F, 10.F, -3.5F}, down, unbounded};
        const ray_request unordered{0, endless.origin, down, not_a_number};
        const vec3 bottomless{-.5F, -unbounded, -.5F};
        const auto pick = [&](const ray_request& ray, const vec3& low, bool cut, product_outcome& failure) {
            return world.objects(ray, &field, {box_of(low, body_high, cut)}, failure);
        };
        for (const auto& [ray, low] : {std::pair{endless, bottomless}, std::pair{unordered, body_low}}) {
            CAPTURE(low.y);
            product_outcome failure;
            CHECK(pick(ray, low, true, failure).empty());
            CHECK(failure.kind == KHAOZ_TILES_OUTCOME_ARGUMENT);
            product_outcome uncut;
            const auto hits = pick(ray, low, false, uncut);
            CHECK_FALSE(uncut.failed());
            REQUIRE(hits.size() == 1);
            CHECK(hits.front().distance == 8.F);
        }

        // A field that stands nowhere cuts nothing.
        field.base_y = not_a_number;
        product_outcome failure;
        const auto hits = pick({0, endless.origin, down, 20.F}, body_low, true, failure);
        CHECK_FALSE(failure.failed());
        REQUIRE(hits.size() == 1);
        CHECK(hits.front().distance == 8.F);
    }

    TEST_CASE("PickExportsRefuseABrokenCutAndCountPastAShortBuffer") {
        test::product_document document;
        auto input = bodies({placed(1, "body", {10, 10, 0}), placed(2, "body", {11, 10, 0})});
        const auto world = document.publish(input);
        const auto view = test::hold(world, world.context);
        khaoz_tiles_ray_request ray{static_cast<std::uint32_t>(sizeof(ray)),
                                    khaoz_native_abi_version(),
                                    0,
                                    {11.F, 5.F, -10.5F},
                                    {0.F, -1.F, 0.F},
                                    10.F};
        std::array<khaoz_tiles_pick_object_slot, 2> slots{};
        khaoz_tiles_product_outcome outcome{};
        std::uint32_t count = 0;
        CHECK(khaoz_tiles_pick_object_candidates(view.get(), &ray, slots.data(), 1, &count, &outcome) ==
              KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK((count == 2 && slots.at(0).object_id == 1 && slots.at(1).object_id == 0));
        REQUIRE(khaoz_tiles_pick_object_candidates(view.get(), &ray, slots.data(), 2, &count, &outcome) == KHAOZ_OK);
        REQUIRE((count == 2 && all_zero(outcome)));

        const auto box = box_of(body_low, body_high);
        std::array<khaoz_tiles_pick_object_hit, 2> hits{};
        khaoz_tiles_pick_result result{};
        const wide_cut open;
        auto field = open.field();
        khaoz_tiles_pick_text_range range{0, 1};
        const std::uint16_t unit = 'b';
        khaoz_tiles_pick_inputs scene{};
        scene.byte_size = static_cast<std::uint32_t>(sizeof(scene));
        scene.abi_version = khaoz_native_abi_version();
        scene.cut = &field;
        scene.cut_archetypes = &range;
        scene.cut_archetype_count = 1;
        scene.cut_units = &unit;
        scene.cut_unit_count = 1;
        std::uint32_t kind = KHAOZ_TILES_PICK_OBJECTS;
        const auto pick = [&](const void* held, std::uint32_t capacity) {
            return khaoz_tiles_pick(held, &ray, kind, &scene, slots.data(), 2, &box, 1, hits.data(), capacity, &result,
                                    &outcome);
        };
        CHECK(pick(view.get(), 1) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK((result.object_count == 2 && all_zero(hits)));
        REQUIRE(pick(view.get(), 2) == KHAOZ_OK);
        CHECK((hits.at(0).object_id == 1 && hits.at(1).object_id == 2 && hits.at(1).distance == 3.F));

        const auto refused = [&](std::string_view name, auto& value, auto broken) {
            CAPTURE(name);
            const auto saved = std::exchange(value, broken);
            CHECK(pick(view.get(), 2) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(all_zero(result));
            value = saved;
        };
        refused("kind", kind, 4U);
        refused("no cells", field.cells, 0U);
        refused("too few texels", field.cells, 2U);
        refused("a texel cut short", field.texel_bytes, 3U);
        refused("cells without a size", field.inverse_cell_size, 0.F);
        refused("cells of no finite size", field.inverse_cell_size, unbounded);
        refused("steps without a height", field.inverse_step_y, not_a_number);
        refused("text past its units", range.unit_count, 2U);
        refused("an archetype without a box", slots.back().archetype, 1U);
        REQUIRE(pick(view.get(), 2) == KHAOZ_OK);

        ray.plane = 1;
        kind = KHAOZ_TILES_PICK_SURFACE;
        CHECK(pick(view.get(), 2) == KHAOZ_OK);
        CHECK((outcome.kind == KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE &&
               outcome.parameter == KHAOZ_TILES_PARAMETER_PLANE && all_zero(result)));

        input.catalog.reset();
        const auto alone = document.publish(input);
        const auto bare = test::hold(alone, alone.context);
        ray.plane = 0;
        CHECK(pick(bare.get(), 2) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(khaoz_tiles_pick_object_candidates(bare.get(), &ray, slots.data(), 2, &count, &outcome) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
    }
}
