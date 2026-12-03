#include <doctest/doctest.h>

#include "khaoz/khaoz_dynamics.h"
#include "khaoz/khaoz_shapes.h"
#include "physics/world/world.hpp"

#include <array>
#include <cmath>
#include <cstddef>
#include <cstdlib>
#include <limits>
#include <new>

namespace {

thread_local std::size_t scalar_allocations = 0;

} // namespace

void* operator new(std::size_t bytes) {
    ++scalar_allocations;
    // NOLINTNEXTLINE(cppcoreguidelines-avoid-malloc): The test executable replaces scalar C++ allocation.
    if (void* memory = std::malloc(bytes == 0 ? 1 : bytes))
        return memory;
    throw std::bad_alloc();
}

void operator delete(void* memory) noexcept {
    // NOLINTNEXTLINE(cppcoreguidelines-avoid-malloc): Match the test executable's scalar allocation.
    std::free(memory);
}

void operator delete(void* memory, std::size_t) noexcept { ::operator delete(memory); }

namespace {

class DynamicsWorld {
  public:
    DynamicsWorld() {
        const khaoz_world_desc desc{sizeof(desc), KHAOZ_NATIVE_ABI_VERSION, {0, 0, 0}, 16, 64, 64,
                                    1024 * 1024,  KHAOZ_WORKER_SINGLE};
        REQUIRE(khaoz_physics_world_create(&desc, &token) == KHAOZ_OK);
    }
    ~DynamicsWorld() { khaoz_physics_world_destroy(token); }
    DynamicsWorld(const DynamicsWorld&) = delete;
    DynamicsWorld& operator=(const DynamicsWorld&) = delete;

    khaoz_installed_shape add_dynamic() const {
        const khaoz_pose pose{{1, 2, 3}, {0, 0, 0, 1}};
        const khaoz_shape_leaf_desc leaf{KHAOZ_SHAPE_BOX, 0, 0, 0, 0, {{0, 0, 0}, pose.orientation}, {1, 1, 1}};
        const khaoz_shape_desc shape{&leaf, nullptr, nullptr, 1, 0, 0};
        const khaoz_body_install body{1, pose, KHAOZ_MOBILITY_DYNAMIC, 1, 1, 0, 1};
        const khaoz_rigid_motion motion{{}, {}, 0};
        khaoz_installed_shape installed{};
        khaoz_operation_error error{};
        REQUIRE(khaoz_physics_install_dynamic(token, &shape, &body, &motion, &installed, &error) == KHAOZ_OK);
        return installed;
    }

    khaoz_installed_shape add_static(uint64_t id, float height) const {
        constexpr khaoz_pose identity{{0, 0, 0}, {0, 0, 0, 1}};
        const khaoz_shape_leaf_desc leaf{KHAOZ_SHAPE_BOX, 0, 0, 0, 0, identity, {1, 1, 1}};
        const khaoz_shape_desc shape{&leaf, nullptr, nullptr, 1, 0, 0};
        const khaoz_body_install body{id, {{0, height, 0}, identity.orientation}, KHAOZ_MOBILITY_STATIC, 1, 1, 0, 0};
        khaoz_installed_shape installed{};
        khaoz_operation_error error{};
        REQUIRE(khaoz_physics_install_shape(token, &shape, &body, &installed, &error) == KHAOZ_OK);
        return installed;
    }

    khaoz_token token{};
};

} // namespace

TEST_SUITE("physics_dynamics") {
    TEST_CASE("KinematicMeshHasUsableSolverMass") {
        DynamicsWorld world;
        constexpr khaoz_pose pose{{0, 0, 0}, {0, 0, 0, 1}};
        constexpr std::array<khaoz_vec3, 3> points{{{-1, 0, -1}, {-1, 0, 1}, {1, 0, 1}}};
        constexpr std::array<uint32_t, 3> indices{0, 1, 2};
        const khaoz_shape_leaf_desc leaf{KHAOZ_SHAPE_MESH, 0, 3, 0, 3, pose, {}};
        const khaoz_shape_desc shape{&leaf, points.data(), indices.data(), 1, 3, 3};
        const khaoz_body_install body{1, pose, KHAOZ_MOBILITY_KINEMATIC, 1, 1, 0, 0};
        const khaoz_rigid_motion motion{{1, 0, 0}, {}, 0};
        khaoz_installed_shape installed{};
        khaoz_operation_error error{};
        REQUIRE(khaoz_physics_install_dynamic(world.token, &shape, &body, &motion, &installed, &error) == KHAOZ_OK);

        std::shared_ptr<khaoz::physics::World> owner;
        REQUIRE(khaoz::physics::World::acquire(world.token, owner) == KHAOZ_OK);
        JPH::BodyIDVector bodies;
        auto& physics = owner->physics();
        physics.GetBodies(bodies);
        REQUIRE(bodies.size() == 1);
        const JPH::BodyLockRead lock(physics.GetBodyLockInterface(), bodies.front());
        REQUIRE(lock.SucceededAndIsInBroadPhase());
        REQUIRE(lock.GetBody().IsKinematic());
        const float inverse_mass = lock.GetBody().GetMotionPropertiesUnchecked()->GetInverseMassUnchecked();
        CHECK(std::isfinite(inverse_mass));
        CHECK(inverse_mass > 0.0f);
    }

    TEST_CASE("BodyRemovalInvalidatesStagedConstraintAndRefusesEntireBatch") {
        DynamicsWorld world;
        const auto body = world.add_dynamic();
        struct Commands {
            khaoz_constraint_desc create;
            khaoz_remove_static remove;
            khaoz_constraint_target retarget;
        } payload{};
        payload.create.logical_id = 2;
        payload.create.kind = KHAOZ_CONSTRAINT_HINGE;
        payload.create.drive = KHAOZ_DRIVE_HINGE_ANGLE;
        payload.create.a.body = body.body;
        payload.create.b.world_pose = {{1, 2, 3}, {0, 0, 0, 1}};
        payload.remove = {{body.body, 0, 0}, 1};
        payload.retarget = {{0, 1, 0}, 1, 0};
        const std::array<khaoz_operation, 3> operations{{
            {KHAOZ_OP_ADD_CONSTRAINT, offsetof(Commands, create), sizeof(payload.create)},
            {KHAOZ_OP_REMOVE_DYNAMIC, offsetof(Commands, remove), sizeof(payload.remove)},
            {KHAOZ_OP_SET_CONSTRAINT_TARGET, offsetof(Commands, retarget), sizeof(payload.retarget)},
        }};
        std::array<khaoz_operation_result, 3> outputs{{{33, 34}, {35, 36}, {37, 38}}};
        const khaoz_batch_view batch{operations.data(), &payload, outputs.data(), 3, sizeof(payload), 3};
        khaoz_operation_error error{};
        CHECK(khaoz_physics_apply(world.token, &batch, &error) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(error.operation_index == 2);
        CHECK(outputs[0].token == 33);
        CHECK(outputs[0].logical_id == 34);
        CHECK(outputs[1].token == 35);
        CHECK(outputs[1].logical_id == 36);
        CHECK(outputs[2].token == 37);
        CHECK(outputs[2].logical_id == 38);
        khaoz_body_record row{};
        CHECK(khaoz_physics_read_dynamic(world.token, body.body, &row) == KHAOZ_OK);
        CHECK(row.pose.position.x == 1);

        auto valid = batch;
        valid.operation_count = 2;
        REQUIRE(khaoz_physics_apply(world.token, &valid, &error) == KHAOZ_OK);
        CHECK(khaoz_physics_read_dynamic(world.token, body.body, &row) == KHAOZ_ERROR_STALE_HANDLE);
        auto target = payload.retarget;
        target.constraint = {outputs[0].token, 0, 0};
        const khaoz_operation operation{KHAOZ_OP_SET_CONSTRAINT_TARGET, 0, sizeof(target)};
        const khaoz_batch_view target_batch{&operation, &target, outputs.data(), 1, sizeof(target), 1};
        CHECK(khaoz_physics_apply(world.token, &target_batch, &error) == KHAOZ_ERROR_STALE_HANDLE);
    }

    TEST_CASE("SingletonConstraintTargetDoesNotAllocate") {
        DynamicsWorld world;
        const auto body = world.add_dynamic();
        khaoz_constraint_desc create{};
        create.logical_id = 2;
        create.kind = KHAOZ_CONSTRAINT_DISTANCE;
        create.drive = KHAOZ_DRIVE_DISTANCE_LENGTH;
        create.a.body = body.body;
        create.b.world_pose = {{1, 2, 1}, {0, 0, 0, 1}};
        create.maximum = 3;
        create.target = 2;
        const khaoz_operation add_operation{KHAOZ_OP_ADD_CONSTRAINT, 0, sizeof(create)};
        khaoz_operation_result output{};
        khaoz_operation_error error{};
        const khaoz_batch_view add_batch{&add_operation, &create, &output, 1, sizeof(create), 1};
        REQUIRE(khaoz_physics_apply(world.token, &add_batch, &error) == KHAOZ_OK);

        khaoz_constraint_target target{{output.token, 0, 0}, 1, 0};
        const khaoz_operation operation{KHAOZ_OP_SET_CONSTRAINT_TARGET, 0, sizeof(target)};
        const khaoz_batch_view batch{&operation, &target, &output, 1, sizeof(target), 1};
        REQUIRE(khaoz_physics_apply(world.token, &batch, &error) == KHAOZ_OK);

        target.target = 1.5f;
        const auto before = scalar_allocations;
        const auto status = khaoz_physics_apply(world.token, &batch, &error);
        const auto allocations = scalar_allocations - before;

        CHECK(status == KHAOZ_OK);
        CHECK(allocations == 0);
    }

    // Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2054
    TEST_CASE("WarmExcludedRayAndCapsuleSweepDoNotAllocate") {
        DynamicsWorld world;
        world.add_static(1, 3);
        const auto floor = world.add_static(2, 0);
        std::array<uint64_t, 3> excluded{42, 1, 1};
        const khaoz_selection selection{excluded.data(), floor.generation, uint32_t(excluded.size()),
                                        KHAOZ_MOBILITY_STATIC, 0};
        constexpr khaoz_pose start{{0, 6, 0}, {0, 0, 0, 1}};
        constexpr khaoz_query sweep{KHAOZ_QUERY_CAPSULE_SWEEP, 0, start, {0, -1, 0}, 8, 0.25f, 0.5f};
        constexpr khaoz_query ray{KHAOZ_QUERY_RAY, 0, start, {0, -1, 0}, 8, 0, 0};
        for (const auto& query : {sweep, ray}) {
            khaoz_counts counts{};
            khaoz_query_result hit{};
            REQUIRE(khaoz_physics_query(world.token, &selection, &query, 1, &hit, 1, &counts) == KHAOZ_OK);
            REQUIRE(hit.logical_id == 2);
            for (int i = 0; i < 3; ++i) {
                const auto before = scalar_allocations;
                const auto status = khaoz_physics_query(world.token, &selection, &query, 1, &hit, 1, &counts);
                const auto allocations = scalar_allocations - before;
                CHECK(status == KHAOZ_OK);
                CHECK(hit.logical_id == 2);
                CHECK(allocations == 0);
            }
        }

        excluded = {2, 2, 42};
        khaoz_counts counts{};
        khaoz_query_result hit{};
        REQUIRE(khaoz_physics_query(world.token, &selection, &sweep, 1, &hit, 1, &counts) == KHAOZ_OK);
        CHECK(hit.logical_id == 1);
    }

    TEST_CASE("RebaseRefusesNonfiniteTargetAndKeepsValidBodyToken") {
        DynamicsWorld world;
        const auto body = world.add_dynamic();
        REQUIRE(khaoz_physics_rebase(world.token, {128, 0, 128}) == KHAOZ_OK);

        const auto infinity = std::numeric_limits<float>::infinity();
        CHECK(khaoz_physics_rebase(world.token, {0, infinity, 0}) == KHAOZ_ERROR_INVALID_ARGUMENT);
        khaoz_body_record row{};
        REQUIRE(khaoz_physics_read_dynamic(world.token, body.body, &row) == KHAOZ_OK);
        CHECK(row.logical_id == 1);
        CHECK(row.pose.position.x == -127);
        CHECK(row.pose.position.y == 2);
        CHECK(row.pose.position.z == -125);
        CHECK(row.sleeping == 0);
    }
}
