#include <doctest/doctest.h>

#include "khaoz/khaoz_native.h"
#include "physics/world/world.hpp"

#include <Jolt/Physics/Body/BodyCreationSettings.h>
#include <Jolt/Physics/Collision/Shape/BoxShape.h>

#include <algorithm>
#include <array>
#include <cfenv>
#include <cstdint>
#include <span>
#include <thread>

namespace {

khaoz_world_desc descriptor(uint32_t pairs = 64, uint32_t contacts = 64) {
    return {sizeof(khaoz_world_desc), KHAOZ_NATIVE_ABI_VERSION, {0, -9.81f, 0}, 16, pairs, contacts, 1024 * 1024,
            KHAOZ_WORKER_SINGLE};
}

class WorldOwner {
  public:
    explicit WorldOwner(uint32_t mode = KHAOZ_WORKER_SINGLE) {
        auto desc = descriptor();
        desc.worker_mode = mode;
        REQUIRE(khaoz_physics_world_create(&desc, &token) == KHAOZ_OK);
    }

    ~WorldOwner() { khaoz_physics_world_destroy(token); }

    WorldOwner(const WorldOwner&) = delete;
    WorldOwner& operator=(const WorldOwner&) = delete;

    khaoz_token token = 0;
};

khaoz_static_box box(uint64_t id) { return {id, {1, 1, 1}, {{2, 3, 4}, {0, 0, 0, 1}}, 1, 0}; }

template <class First, class Second> struct Payloads {
    First first;
    Second second;
};

template <class T, std::size_t N>
khaoz_status apply(khaoz_token world, const T& payloads, const std::array<khaoz_operation, N>& operations,
                   std::array<khaoz_operation_result, N>& results, khaoz_operation_error& error) {
    const khaoz_batch_view batch{operations.data(), &payloads, results.data(), N, sizeof(payloads), N};
    return khaoz_physics_apply(world, &batch, &error);
}

khaoz_token add(khaoz_token world, uint64_t id) {
    std::array<khaoz_operation_result, 1> results{};
    khaoz_operation_error error{};
    REQUIRE(apply(world, box(id), std::array{khaoz_operation{KHAOZ_OP_ADD_STATIC_BOX, 0, sizeof(khaoz_static_box)}},
                  results, error) == KHAOZ_OK);
    REQUIRE(results[0].token != 0);
    REQUIRE(results[0].logical_id == id);
    return results[0].token;
}

khaoz_status remove(khaoz_token world, khaoz_token body, uint64_t id) {
    std::array<khaoz_operation_result, 1> results{};
    khaoz_operation_error error{};
    auto status =
        apply(world, khaoz_remove_static{{body, 0, 0}, id},
              std::array{khaoz_operation{KHAOZ_OP_REMOVE_STATIC, 0, sizeof(khaoz_remove_static)}}, results, error);
    if (status != KHAOZ_OK) {
        CHECK(error.operation_index == 0);
        CHECK(error.logical_id == id);
        CHECK(error.token == body);
    }
    return status;
}

uint64_t publish(khaoz_token world) {
    uint64_t pending = 0;
    uint64_t completed = 0;
    REQUIRE(khaoz_physics_step_prepare(world, 1.0f / 60, 1, &pending) == KHAOZ_OK);
    REQUIRE(khaoz_physics_publish(world, pending, 1, &completed) == KHAOZ_OK);
    REQUIRE(completed == pending);
    return completed;
}

} // namespace

TEST_SUITE("physics_world") {

    TEST_CASE("LateBadReferenceLeavesWorldUnchanged") {
        const WorldOwner world;
        const auto existing = add(world.token, 10);
        const Payloads payloads{box(20), khaoz_remove_static{{0, 9, 0}, 30}};
        const std::array operations{
            khaoz_operation{KHAOZ_OP_ADD_STATIC_BOX, 0, sizeof(payloads.first)},
            khaoz_operation{KHAOZ_OP_REMOVE_STATIC, offsetof(decltype(payloads), second), sizeof(payloads.second)},
        };
        std::array<khaoz_operation_result, 2> results{{{90, 91}, {92, 93}}};
        khaoz_operation_error error{};
        CHECK(apply(world.token, payloads, operations, results, error) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(error.operation_index == 1);
        CHECK(error.logical_id == 30);
        CHECK(results[0].token == 90);
        CHECK(results[1].token == 92);
        const auto tick = publish(world.token);
        khaoz_counts counts{};
        khaoz_body_record body{};
        REQUIRE(khaoz_physics_read(world.token, tick, KHAOZ_RECORD_BODY, &body, 1, &counts) == KHAOZ_OK);
        CHECK(counts.written == 1);
        CHECK(body.logical_id == 10);
        REQUIRE(remove(world.token, existing, 10) == KHAOZ_OK);
        const auto next = add(world.token, 20);
        CHECK(next != existing);
        CHECK(remove(world.token, existing, 10) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(remove(world.token, next, 20) == KHAOZ_OK);
    }

    TEST_CASE("EarlierStagedCreateCanBeRemovedBeforePublication") {
        const WorldOwner world;
        const Payloads payloads{box(20), khaoz_remove_static{{0, 1, 0}, 20}};
        const std::array operations{
            khaoz_operation{KHAOZ_OP_ADD_STATIC_BOX, 0, sizeof(payloads.first)},
            khaoz_operation{KHAOZ_OP_REMOVE_STATIC, offsetof(decltype(payloads), second), sizeof(payloads.second)},
        };
        std::array<khaoz_operation_result, 2> results{};
        khaoz_operation_error error{};
        REQUIRE(apply(world.token, payloads, operations, results, error) == KHAOZ_OK);
        CHECK(remove(world.token, results[0].token, 20) == KHAOZ_ERROR_STALE_HANDLE);
        const auto tick = publish(world.token);
        khaoz_counts counts{};
        REQUIRE(khaoz_physics_read(world.token, tick, KHAOZ_RECORD_BODY, nullptr, 0, &counts) == KHAOZ_OK);
        CHECK(counts.required == 0);
    }

    TEST_CASE("InvalidTokenRefusesOnlyItsBrokenRule") {
        const WorldOwner world;
        const WorldOwner other;
        const auto current = add(world.token, 1);
        auto live = current;
        const auto foreign = add(other.token, 1);
        khaoz_token broken = 0;
        khaoz_status expected = KHAOZ_OK;
        SUBCASE("stale") {
            REQUIRE(remove(world.token, current, 1) == KHAOZ_OK);
            live = add(world.token, 1);
            REQUIRE(live != current);
            broken = current;
            expected = KHAOZ_ERROR_STALE_HANDLE;
        }
        SUBCASE("wrong kind") {
            broken = world.token;
            expected = KHAOZ_ERROR_WRONG_KIND;
        }
        SUBCASE("wrong world") {
            broken = foreign;
            expected = KHAOZ_ERROR_WRONG_WORLD;
        }
        REQUIRE(expected != KHAOZ_OK);
        CHECK(remove(world.token, broken, 1) == expected);
        CHECK(remove(other.token, foreign, 1) == KHAOZ_OK);
        CHECK(remove(world.token, live, 1) == KHAOZ_OK);
    }

    TEST_CASE("ShortReadRetainsTickAndDestination") {
        const WorldOwner world(KHAOZ_WORKER_POOL);
        add(world.token, 20);
        add(world.token, 10);
        const auto completed = publish(world.token);
        std::array<khaoz_body_record, 2> records{};
        auto destination_bytes = std::as_writable_bytes(std::span{records});
        constexpr auto sentinel = std::byte{0x5a};
        std::ranges::fill(destination_bytes, sentinel);
        khaoz_counts counts{};
        CHECK(khaoz_physics_read(world.token, completed, KHAOZ_RECORD_BODY, records.data(), 1, &counts) ==
              KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(counts.written == 0);
        CHECK(counts.required == records.size());
        CHECK(std::ranges::all_of(destination_bytes, [](std::byte value) { return value == sentinel; }));
        REQUIRE(khaoz_physics_read(world.token, completed, KHAOZ_RECORD_BODY, records.data(), uint32_t(records.size()),
                                   &counts) == KHAOZ_OK);
        CHECK(counts.written == records.size());
        CHECK(records[0].logical_id == 10);
        CHECK(records[1].logical_id == 20);
        CHECK(records[0].pose.position.y == 3);
    }

    TEST_CASE("PendingReadAndPublicationBelongToThePreparingThread") {
        const WorldOwner world;
        add(world.token, 10);
        const auto first = publish(world.token);
        uint64_t pending = 0;
        REQUIRE(khaoz_physics_step_prepare(world.token, 1.0f / 60, 1, &pending) == KHAOZ_OK);
        khaoz_counts counts{};
        khaoz_body_record body{};
        CHECK(khaoz_physics_read(world.token, pending, KHAOZ_RECORD_BODY, &body, 1, &counts) == KHAOZ_OK);
        CHECK(body.logical_id == 10);
        khaoz_status read = KHAOZ_OK;
        khaoz_status accept = KHAOZ_OK;
        std::thread other([&] {
            khaoz_counts other_counts{};
            uint64_t completed = 0;
            read = khaoz_physics_read(world.token, pending, KHAOZ_RECORD_BODY, nullptr, 0, &other_counts);
            accept = khaoz_physics_publish(world.token, pending, 1, &completed);
        });
        other.join();
        CHECK(read == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(accept == KHAOZ_ERROR_INVALID_ARGUMENT);
        uint64_t completed = 0;
        CHECK(khaoz_physics_publish(world.token, pending, 0, &completed) == KHAOZ_ERROR_FAULTED);
        CHECK(completed == first);
        CHECK(khaoz_physics_read(world.token, first, KHAOZ_RECORD_BODY, &body, 1, &counts) == KHAOZ_OK);
        CHECK(khaoz_physics_step_prepare(world.token, 1.0f / 60, 1, &pending) == KHAOZ_ERROR_FAULTED);
    }

    TEST_CASE("CapacityFaultDoesNotPublishTick") {
        auto desc = descriptor();
        SUBCASE("limited contacts") { desc.contact_capacity = 1; }
        SUBCASE("adequate capacity in the pool") { desc.worker_mode = KHAOZ_WORKER_POOL; }
        khaoz::physics::World world(1, desc);
        uint64_t first = 0;
        uint64_t pending = 0;
        REQUIRE(world.prepare(1.0f / 60, 1, pending) == KHAOZ_OK);
        REQUIRE(world.publish(pending, true, first) == KHAOZ_OK);

        auto& bodies = world.physics().GetBodyInterface();
        JPH::RefConst<JPH::Shape> shape = new JPH::BoxShape(JPH::Vec3::sReplicate(1));
        for (uint64_t i = 0; i < 4; ++i) {
            JPH::BodyCreationSettings settings(shape.GetPtr(), JPH::RVec3(0, 0.4f * float(i), 0),
                                               JPH::Quat::sIdentity(), JPH::EMotionType::Dynamic, 1);
            settings.mUserData = i + 1;
            REQUIRE_FALSE(bodies.CreateAndAddBody(settings, JPH::EActivation::Activate).IsInvalid());
        }

        const auto status = world.prepare(1.0f / 60, 1, pending);
        uint64_t completed = 0;
        if (desc.contact_capacity == 1) {
            CHECK(status == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
            CHECK(pending == 0);
            CHECK(world.publish(pending, true, completed) == KHAOZ_ERROR_FAULTED);
            CHECK(completed == first);
            khaoz_counts counts{};
            CHECK(world.read(first, khaoz::physics::RecordKind::contact, nullptr, 0, counts) == KHAOZ_OK);
            CHECK(counts.required == 0);
            CHECK(world.prepare(1.0f / 60, 1, pending) == KHAOZ_ERROR_FAULTED);
        } else {
            REQUIRE(status == KHAOZ_OK);
            REQUIRE(world.publish(pending, true, completed) == KHAOZ_OK);
            CHECK(completed > first);
            std::array<khaoz_contact_record, 64> records{};
            khaoz_counts counts{};
            REQUIRE(world.read(completed, khaoz::physics::RecordKind::contact, records.data(), uint32_t(records.size()),
                               counts) == KHAOZ_OK);
            REQUIRE(counts.written > 1);
            for (uint32_t i = 0; i < counts.written; ++i) {
                CHECK(records[i].body_a > 0);
                CHECK(records[i].body_a < records[i].body_b);
                CHECK(records[i].point_count > 0);
            }
        }
    }

    TEST_CASE("SolverEntryRestoresTheCallersRoundingMode") {
        const WorldOwner world(KHAOZ_WORKER_POOL);
        const int previous = std::fegetround();
        REQUIRE(std::fesetround(FE_DOWNWARD) == 0);
        uint64_t pending = 0;
        const auto status = khaoz_physics_step_prepare(world.token, 1.0f / 60, 1, &pending);
        const int restored = std::fegetround();
        REQUIRE(std::fesetround(previous) == 0);
        CHECK(status == KHAOZ_OK);
        CHECK(restored == FE_DOWNWARD);
    }

} // TEST_SUITE
