#include <doctest/doctest.h>

#include "khaoz/khaoz_cloth.h"
#include "khaoz/khaoz_shapes.h"

#include <array>
#include <cstddef>

namespace {

class ClothWorld {
  public:
    ClothWorld() {
        const khaoz_world_desc desc{sizeof(desc), KHAOZ_NATIVE_ABI_VERSION, {0, -9.81f, 0}, 16, 64, 64,
                                    1024 * 1024,  KHAOZ_WORKER_SINGLE};
        REQUIRE(khaoz_physics_world_create(&desc, &token) == KHAOZ_OK);
    }

    ~ClothWorld() { khaoz_physics_world_destroy(token); }
    ClothWorld(const ClothWorld&) = delete;
    ClothWorld& operator=(const ClothWorld&) = delete;

    khaoz_token token{};
};

} // namespace

TEST_SUITE("wearable_cloth") {
    TEST_CASE("FixedTickUsesWorldGravityAndRetainsTheAcceptedGenerationOnRefusal") {
        ClothWorld world;
        std::array<khaoz_cloth_node, 3> nodes{{
            {{0, 1, 0}, {0, 1, 0}, 1, 0, 0, 0, 10},
            {{1, 1, 0}, {1, 1, 0}, 1, 10, 0, 0, 20},
            {{0, 1, 1}, {0, 1, 1}, 1, 10, 0, 0, 30},
        }};
        const khaoz_cloth_triangle triangle{0, 2, 1};
        const khaoz_cloth_bind_desc bind{
            nodes.data(), &triangle, nullptr, nullptr, 3, 1, 0, 0, .001f, 0, 0, 0, 1, 1, 0, 1, nullptr, {}};
        khaoz_token cloth{};
        REQUIRE(khaoz_cloth_bind(world.token, &bind, &cloth) == KHAOZ_OK);
        const std::array<khaoz_vec3, 3> skin{{nodes[0].fitted, nodes[1].fitted, nodes[2].fitted}};
        khaoz_cloth_pose_batch pose{skin.data(), skin.data(), nullptr, 1, 1, 3, 0};
        REQUIRE(khaoz_cloth_pose(world.token, cloth, &pose) == KHAOZ_OK);
        uint64_t pending{};
        uint64_t completed{};
        REQUIRE(khaoz_physics_step_prepare(world.token, 1.0f / 120.0f, 1, &pending) == KHAOZ_OK);
        REQUIRE(khaoz_physics_publish(world.token, pending, 1, &completed) == KHAOZ_OK);

        std::array<khaoz_cloth_vertex, 3> surface{};
        khaoz_counts counts{};
        REQUIRE(khaoz_cloth_read(world.token, cloth, 1, surface.data(), uint32_t(surface.size()), &counts) == KHAOZ_OK);
        REQUIRE(counts.written == surface.size());
        CHECK(surface[0].source_id == 10);
        CHECK(surface[0].current.y == 1);
        CHECK(surface[1].source_id == 20);
        CHECK(surface[1].previous.y == 1);
        CHECK(surface[1].current.y == doctest::Approx(1 - 9.81f / (120 * 120)).epsilon(.0001));
        CHECK(surface[2].source_id == 30);

        pose.epoch = 0;
        pose.generation = 2;
        CHECK(khaoz_cloth_pose(world.token, cloth, &pose) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(khaoz_cloth_read(world.token, cloth, 1, surface.data(), uint32_t(surface.size()), &counts) == KHAOZ_OK);
        CHECK(khaoz_cloth_read(world.token, cloth, 2, surface.data(), uint32_t(surface.size()), &counts) ==
              KHAOZ_ERROR_STALE_HANDLE);
        REQUIRE(khaoz_cloth_release(world.token, cloth) == KHAOZ_OK);
        CHECK(khaoz_cloth_read(world.token, cloth, 1, surface.data(), uint32_t(surface.size()), &counts) ==
              KHAOZ_ERROR_STALE_HANDLE);
    }
    TEST_CASE("TeleportDiscoversSupportAtDisjointDestinationOnFirstTick") {
        ClothWorld world;
        const khaoz_pose identity{{0, 0, 0}, {0, 0, 0, 1}};
        const khaoz_shape_leaf_desc leaf{KHAOZ_SHAPE_BOX, 0, 0, 0, 0, identity, {2, .1f, 2}};
        const khaoz_shape_desc shape{&leaf, nullptr, nullptr, 1, 0, 0};
        const khaoz_body_install support{100, {{32, -.1f, 0}, identity.orientation}, KHAOZ_MOBILITY_STATIC, 1, 0, 0, 0};
        khaoz_installed_shape installed{};
        khaoz_operation_error error{};
        REQUIRE(khaoz_physics_install_shape(world.token, &shape, &support, &installed, &error) == KHAOZ_OK);

        const std::array<khaoz_cloth_node, 3> nodes{{
            {{0, 0, 0}, {0, 0, 0}, 1, 5, 0, 0, 10},
            {{1, 0, 0}, {1, 0, 0}, 1, 5, 0, 0, 20},
            {{0, 0, 1}, {0, 0, 1}, 1, 5, 0, 0, 30},
        }};
        const khaoz_cloth_triangle triangle{0, 2, 1};
        const khaoz_cloth_bind_desc bind{
            nodes.data(), &triangle, nullptr, nullptr, 3, 1, 0, 0, .001f, 0, 0, 0, 1, 1, 0, 1, nullptr, {}};
        khaoz_token cloth{};
        REQUIRE(khaoz_cloth_bind(world.token, &bind, &cloth) == KHAOZ_OK);
        const std::array<khaoz_vec3, 3> destination{{{32, 0, 0}, {33, 0, 0}, {32, 0, 1}}};
        const khaoz_cloth_reset_desc reset{destination.data(), nullptr, 2, {}, KHAOZ_CLOTH_TELEPORT, 3, 0};
        REQUIRE(khaoz_cloth_reset(world.token, cloth, &reset) == KHAOZ_OK);
        const khaoz_cloth_pose_batch pose{destination.data(), destination.data(), nullptr, 2, 1, 3, 0};
        REQUIRE(khaoz_cloth_pose(world.token, cloth, &pose) == KHAOZ_OK);
        uint64_t pending{}, completed{};
        REQUIRE(khaoz_physics_step_prepare(world.token, 1.0f / 120.0f, 1, &pending) == KHAOZ_OK);
        REQUIRE(khaoz_physics_publish(world.token, pending, 1, &completed) == KHAOZ_OK);

        std::array<khaoz_cloth_vertex, 3> surface{};
        khaoz_counts counts{};
        REQUIRE(khaoz_cloth_read(world.token, cloth, 1, surface.data(), uint32_t(surface.size()), &counts) == KHAOZ_OK);
        CHECK(surface[0].previous.x == 32);
        CHECK(surface[0].previous.y == 0);
        CHECK(surface[0].current.y >= .0009f);
    }
    TEST_CASE("PendingCorrectionCannotMoveImmobileNodes") {
        ClothWorld world;
        const std::array<khaoz_cloth_node, 3> nodes{{
            {{.002f, 1, 0}, {.002f, 1, 0}, 0, 10, 0, 0, 10},
            {{1, 1, 0}, {1, 1, 0}, 1, 10, 0, 0, 20},
            {{0, 1, 1}, {0, 1, 1}, 1, 10, 0, 0, 30},
        }};
        const khaoz_cloth_triangle triangle{0, 2, 1};
        const khaoz_cloth_bind_desc bind{
            nodes.data(), &triangle, nullptr, nullptr, 3, 1, 0, 0, .001f, 0, 0, 0, 1, 1, 0, 1, nullptr, {}};
        khaoz_token cloth{};
        REQUIRE(khaoz_cloth_bind(world.token, &bind, &cloth) == KHAOZ_OK);
        const std::array<khaoz_vec3, 3> skin{{nodes[0].fitted, nodes[1].fitted, nodes[2].fitted}};
        khaoz_cloth_reset_desc shift{skin.data(), nullptr, 1, {100000, 0, 0}, KHAOZ_CLOTH_REBASE, 3, 0};
        REQUIRE(khaoz_cloth_reset(world.token, cloth, &shift) == KHAOZ_OK);
        auto far_skin = skin;
        for (auto& point : far_skin)
            point.x += shift.translation.x;
        khaoz_cloth_pose_batch pose{far_skin.data(), far_skin.data(), nullptr, 1, 1, 3, 0};
        REQUIRE(khaoz_cloth_pose(world.token, cloth, &pose) == KHAOZ_OK);
        uint64_t pending{};
        REQUIRE(khaoz_physics_step_prepare(world.token, 1.0f / 120.0f, 1, &pending) == KHAOZ_OK);
        auto proposed = skin;
        std::array<khaoz_cloth_vertex, 3> reading{};
        khaoz_counts counts{};
        REQUIRE(khaoz_cloth_read(world.token, cloth, 1, reading.data(), 3, &counts) == KHAOZ_OK);
        for (std::size_t i = 0; i < proposed.size(); i++)
            proposed[i] = reading[i].current;
        proposed[0].y += .002f;
        CHECK(khaoz_cloth_correct(world.token, cloth, 1, proposed.data(), uint32_t(proposed.size())) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        proposed[0] = reading[0].current;
        REQUIRE(khaoz_cloth_correct(world.token, cloth, 1, proposed.data(), 3) == KHAOZ_OK);
        uint64_t completed{};
        REQUIRE(khaoz_physics_publish(world.token, pending, 1, &completed) == KHAOZ_OK);
        shift.translation.x = -100000;
        REQUIRE(khaoz_cloth_reset(world.token, cloth, &shift) == KHAOZ_OK);
        pose.opening = pose.closing = skin.data();
        pose.generation = 2;
        REQUIRE(khaoz_cloth_pose(world.token, cloth, &pose) == KHAOZ_OK);
        REQUIRE(khaoz_physics_step_prepare(world.token, 1.0f / 120.0f, 1, &pending) == KHAOZ_OK);
        REQUIRE(khaoz_cloth_read(world.token, cloth, 2, reading.data(), 3, &counts) == KHAOZ_OK);
        CHECK(reading[0].current.x == nodes[0].fitted.x);
    }

    TEST_CASE("PendingCorrectionCannotCompoundTheDisplacementBound") {
        ClothWorld world;
        const std::array<khaoz_cloth_node, 3> nodes{{
            {{0, 1, 0}, {0, 1, 0}, 1, 10, 0, 0, 10},
            {{1, 1, 0}, {1, 1, 0}, 1, 10, 0, 0, 20},
            {{0, 1, 1}, {0, 1, 1}, 1, 10, 0, 0, 30},
        }};
        const khaoz_cloth_triangle triangle{0, 2, 1};
        const khaoz_cloth_bind_desc bind{
            nodes.data(), &triangle, nullptr, nullptr, 3, 1, 0, 0, .001f, 0, 0, 0, 1, 1, 0, 1, nullptr, {}};
        khaoz_token cloth{};
        REQUIRE(khaoz_cloth_bind(world.token, &bind, &cloth) == KHAOZ_OK);
        const std::array<khaoz_vec3, 3> skin{{nodes[0].fitted, nodes[1].fitted, nodes[2].fitted}};
        const khaoz_cloth_pose_batch pose{skin.data(), skin.data(), nullptr, 1, 1, 3, 0};
        REQUIRE(khaoz_cloth_pose(world.token, cloth, &pose) == KHAOZ_OK);
        uint64_t pending{};
        REQUIRE(khaoz_physics_step_prepare(world.token, 1.0f / 120.0f, 1, &pending) == KHAOZ_OK);
        auto proposed = skin;
        proposed[0].y += .0025f;
        REQUIRE(khaoz_cloth_correct(world.token, cloth, 1, proposed.data(), uint32_t(proposed.size())) == KHAOZ_OK);
        proposed[0].y += .003f;
        CHECK(khaoz_cloth_correct(world.token, cloth, 1, proposed.data(), uint32_t(proposed.size())) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
    }
    TEST_CASE("RejectedMaterialDoesNotBecomeAcceptedReadback") {
        ClothWorld world;
        const std::array<khaoz_cloth_node, 3> nodes{{
            {{0, 1, 0}, {0, 1, 0}, 1, 10, 0, 0, 10},
            {{1, 1, 0}, {1, 1, 0}, 1, 10, 0, 0, 20},
            {{0, 1, 1}, {0, 1, 1}, 1, 10, 0, 0, 30},
        }};
        const khaoz_cloth_triangle triangle{0, 2, 1};
        const khaoz_cloth_bind_desc bind{
            nodes.data(), &triangle, nullptr, nullptr, 3, 1, 0, 0, .001f, 0, 0, 0, 1, 1, 0, 1, nullptr, {}};
        khaoz_token cloth{};
        REQUIRE(khaoz_cloth_bind(world.token, &bind, &cloth) == KHAOZ_OK);
        const std::array<khaoz_vec3, 3> skin{{nodes[0].fitted, nodes[1].fitted, nodes[2].fitted}};
        khaoz_cloth_pose_batch pose{skin.data(), skin.data(), nullptr, 1, 1, 3, 0};
        REQUIRE(khaoz_cloth_pose(world.token, cloth, &pose) == KHAOZ_OK);
        uint64_t pending{}, completed{};
        REQUIRE(khaoz_physics_step_prepare(world.token, 1.0f / 120.0f, 1, &pending) == KHAOZ_OK);
        std::array<khaoz_cloth_vertex, 3> reading{};
        khaoz_counts counts{};
        REQUIRE(khaoz_cloth_read(world.token, cloth, 1, reading.data(), uint32_t(reading.size()), &counts) == KHAOZ_OK);
        const float refused_height = reading[0].current.y;
        REQUIRE(khaoz_cloth_reject_tick(world.token, cloth, 1) == KHAOZ_OK);
        REQUIRE(khaoz_physics_publish(world.token, pending, 1, &completed) == KHAOZ_OK);
        CHECK(completed == 1);
        CHECK(khaoz_cloth_read(world.token, cloth, 1, reading.data(), uint32_t(reading.size()), &counts) ==
              KHAOZ_ERROR_STALE_HANDLE);
        REQUIRE(khaoz_cloth_read(world.token, cloth, 0, reading.data(), uint32_t(reading.size()), &counts) == KHAOZ_OK);
        CHECK(reading[0].current.y == nodes[0].fitted.y);

        pose.generation = 2;
        REQUIRE(khaoz_cloth_pose(world.token, cloth, &pose) == KHAOZ_OK);
        REQUIRE(khaoz_physics_step_prepare(world.token, 1.0f / 120.0f, 1, &pending) == KHAOZ_OK);
        REQUIRE(khaoz_cloth_read(world.token, cloth, 2, reading.data(), uint32_t(reading.size()), &counts) == KHAOZ_OK);
        CHECK(reading[0].previous.y == refused_height);
        CHECK(reading[0].current.y < refused_height);
        REQUIRE(khaoz_physics_publish(world.token, pending, 1, &completed) == KHAOZ_OK);
        REQUIRE(khaoz_cloth_read(world.token, cloth, 2, reading.data(), uint32_t(reading.size()), &counts) == KHAOZ_OK);
        CHECK(reading[0].previous.y == nodes[0].fitted.y);
    }
}
