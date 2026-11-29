#include <doctest/doctest.h>

#include "khaoz/khaoz_native.h"
#include "physics/world/world.hpp"

#include "physics/world/cost_probe.hpp"
#include "physics/world/fp_scope.hpp"
#include "physics/world/worker_pool.hpp"

#include <Jolt/Core/FPFlushDenormals.h>
#include <Jolt/Core/JobSystemThreadPool.h>
#include <Jolt/Core/Memory.h>
#include <Jolt/Core/Profiler.h>
#include <Jolt/Physics/Body/BodyCreationSettings.h>
#include <Jolt/Physics/Collision/Shape/BoxShape.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cfenv>
#include <cstdint>
#include <future>
#include <limits>
#include <new>
#include <span>
#include <thread>
#include <utility>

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

void check_result_storage(std::span<const khaoz_operation_result> results,
                          std::span<const khaoz_operation_result> sentinels) {
    CHECK(std::ranges::equal(std::as_bytes(results), std::as_bytes(sentinels)));
}

void check_only_body(const WorldOwner& world, uint64_t logical_id) {
    const auto tick = publish(world.token);
    khaoz_counts counts{};
    khaoz_body_record body{};
    REQUIRE(khaoz_physics_read(world.token, tick, KHAOZ_RECORD_BODY, &body, 1, &counts) == KHAOZ_OK);
    CHECK(counts.written == 1);
    CHECK(body.logical_id == logical_id);
}

#if defined(JPH_USE_SSE)
constexpr uint32_t flush_mask = uint32_t{_MM_FLUSH_ZERO_MASK} | uint32_t{_MM_DENORMALS_ZERO_MASK};
using FlushSubnormals = JPH::FPControlWord<flush_mask, flush_mask>;
#else
using FlushSubnormals = JPH::FPFlushDenormals;
#endif

class RestoreFpEnvironment {
  public:
    RestoreFpEnvironment() { REQUIRE(std::fegetenv(&original_) == 0); }
    ~RestoreFpEnvironment() { std::fesetenv(&original_); }

    RestoreFpEnvironment(const RestoreFpEnvironment&) = delete;
    RestoreFpEnvironment& operator=(const RestoreFpEnvironment&) = delete;

  private:
    std::fenv_t original_{};
};

struct FpObservation {
    int rounding;
    uint32_t midpoint;
    uint32_t subnormal_output;
    uint32_t subnormal_input;
};

FpObservation observe_fp() noexcept {
    const volatile float one = 1.0f;
    const volatile float half_ulp = 0x1p-24f;
    const volatile float minimum_normal = std::numeric_limits<float>::min();
    const volatile float near_half = 0x1.000002p-1f;
    const volatile float minimum_subnormal = std::numeric_limits<float>::denorm_min();
    const volatile float normal_scale = 0x1p23f;
    return {std::fegetround(), std::bit_cast<uint32_t>(one + half_ulp),
            std::bit_cast<uint32_t>(minimum_normal * near_half),
            std::bit_cast<uint32_t>(minimum_subnormal * normal_scale)};
}

void check_caller_fp(const FpObservation& state) {
    CHECK(state.rounding == FE_UPWARD);
    CHECK(state.midpoint == 0x3f800001u);
    CHECK(state.subnormal_output == 0u);
    CHECK(state.subnormal_input == 0u);
}

void check_solver_fp(const FpObservation& state) {
    CHECK(state.rounding == FE_TONEAREST);
    CHECK(state.midpoint == 0x3f800000u);
    CHECK(state.subnormal_output == 0x00400000u);
    CHECK(state.subnormal_input == 0x00800000u);
}

class RefuseJoltAllocation {
  public:
    explicit RefuseJoltAllocation(FpObservation& inside) noexcept
        : original_(std::exchange(JPH::Allocate, fail)), aligned_(std::exchange(JPH::AlignedAllocate, fail_aligned)) {
        inside_ = &inside;
    }

    ~RefuseJoltAllocation() {
        JPH::Allocate = original_;
        JPH::AlignedAllocate = aligned_;
        inside_ = nullptr;
    }

    RefuseJoltAllocation(const RefuseJoltAllocation&) = delete;
    RefuseJoltAllocation& operator=(const RefuseJoltAllocation&) = delete;

  private:
    [[noreturn]] static void* fail(size_t) {
        *inside_ = observe_fp();
        throw std::bad_alloc();
    }

    [[noreturn]] static void* fail_aligned(size_t size, size_t) { fail(size); }

    static inline FpObservation* inside_ = nullptr;
    JPH::AllocateFunction original_;
    JPH::AlignedAllocateFunction aligned_;
};

} // namespace

TEST_SUITE("physics_world") {

    TEST_CASE("LateBadReferenceLeavesWorldUnchanged") {
        const WorldOwner world;
        const WorldOwner control;
        const auto existing = add(world.token, 10);
        add(control.token, 10);
        const auto retired = add(world.token, 11);
        const auto control_retired = add(control.token, 11);
        REQUIRE(remove(world.token, retired, 11) == KHAOZ_OK);
        REQUIRE(remove(control.token, control_retired, 11) == KHAOZ_OK);

        const Payloads payloads{box(20), khaoz_remove_static{{0, 9, 0}, 30}};
        const std::array operations{
            khaoz_operation{KHAOZ_OP_ADD_STATIC_BOX, 0, sizeof(payloads.first)},
            khaoz_operation{KHAOZ_OP_REMOVE_STATIC, offsetof(decltype(payloads), second), sizeof(payloads.second)},
        };
        const std::array<khaoz_operation_result, 2> sentinels{{{90, 91}, {92, 93}}};
        auto results = sentinels;
        khaoz_operation_error error{};
        CHECK(apply(world.token, payloads, operations, results, error) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(error.operation_index == 1);
        CHECK(error.logical_id == 30);
        check_result_storage(results, sentinels);
        check_only_body(world, 10);

        const auto next = add(world.token, 20);
        const auto control_next = add(control.token, 20);
        using khaoz::physics::Token;
        REQUIRE(Token::slot(control_next) == Token::slot(control_retired));
        CHECK(Token::slot(next) == Token::slot(retired));
        CHECK(Token::generation(next) == Token::generation(control_next));
        CHECK(remove(world.token, retired, 11) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(remove(world.token, existing, 10) == KHAOZ_OK);
        CHECK(remove(world.token, next, 20) == KHAOZ_OK);
    }

    TEST_CASE("OverflowingWorldBoundsRefuseTheWholeBatch") {
        const WorldOwner world;
        const auto existing = add(world.token, 10);
        auto overflowing = box(30);
        overflowing.pose.position.x = 3e38f;
        overflowing.half_extents.x = 2e38f;
        const Payloads payloads{box(20), overflowing};
        const std::array operations{
            khaoz_operation{KHAOZ_OP_ADD_STATIC_BOX, 0, sizeof(payloads.first)},
            khaoz_operation{KHAOZ_OP_ADD_STATIC_BOX, offsetof(decltype(payloads), second), sizeof(payloads.second)},
        };
        const std::array<khaoz_operation_result, 2> sentinels{{{90, 91}, {92, 93}}};
        auto results = sentinels;
        khaoz_operation_error error{};
        REQUIRE(apply(world.token, payloads, operations, results, error) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(error.operation_index == 1);
        CHECK(error.logical_id == 30);
        check_result_storage(results, sentinels);
        check_only_body(world, 10);
        CHECK(remove(world.token, existing, 10) == KHAOZ_OK);
        add(world.token, 20);
        add(world.token, 30);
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

#if KHAOZ_COST_PROBES && defined(JPH_EXTERNAL_PROFILE)
    TEST_CASE("CombinedVelocityAndCollisionWorkStaysUnattributed") {
        REQUIRE(khaoz_physics_cost_begin(0) == KHAOZ_OK);
        khaoz_physics_cost_cloth_observer(+[](int32_t) -> int32_t { return -1; });
        {
            const khaoz::physics::CostWorkerScope workers;
            {
                const JPH::ExternalProfileMeasurement collide("SoftBodyMotionProperties::DetermineCollisionPlanes");
            }
            {
                const JPH::ExternalProfileMeasurement solve("SoftBodyMotionProperties::ApplyEdgeConstraints");
            }
            {
                const JPH::ExternalProfileMeasurement mixed(
                    "SoftBodyMotionProperties::ApplyCollisionConstraintsAndUpdateVelocities");
            }
        }
        khaoz_physics_cost_cloth_observer(nullptr);
        std::array<uint64_t, KHAOZ_COST_COUNT> metrics{};
        REQUIRE(khaoz_physics_cost_end(metrics.data(), KHAOZ_COST_COUNT) == KHAOZ_OK);
        CHECK(metrics[KHAOZ_COST_VENDOR_COLLISION] == 1);
        CHECK(metrics[KHAOZ_COST_VENDOR_SOLVE] == 1);
    }
#endif

#if KHAOZ_COST_PROBES
    TEST_CASE("ClothObserverPreservesSolverFpAtEntryAndExit") {
        using namespace khaoz::physics;
        const FpScope solver;
        khaoz_physics_cost_cloth_observer(+[](int32_t) -> int32_t {
            std::fesetround(FE_UPWARD);
            return -1;
        });
        {
            const ClothCostPhaseScope material(ClothCostPhase::material);
            check_solver_fp(observe_fp());
        }
        check_solver_fp(observe_fp());
        khaoz_physics_cost_cloth_observer(nullptr);
    }
#endif

    TEST_CASE("SolverEntryRestoresTheCallersFpEnvironment") {
#if defined(_MSC_VER) && (!defined(KHAOZ_NATIVE_FENV_ACCESS) || defined(_M_FP_CONTRACT))
        FAIL_CHECK("MSVC world tests require floating-point environment access with contraction disabled");
#endif
        const WorldOwner world(KHAOZ_WORKER_POOL);
        const RestoreFpEnvironment restore;
        const FlushSubnormals flush;
        REQUIRE(std::fesetround(FE_UPWARD) == 0);
        check_caller_fp(observe_fp());

        uint64_t pending = 0;
        CHECK(khaoz_physics_step_prepare(world.token, 1.0f / 60, 1, &pending) == KHAOZ_OK);
        check_caller_fp(observe_fp());
    }

    TEST_CASE("PhysicsWorkerRoundsToNearestAndPreservesSubnormals") {
        struct WorkerObservation {
            FpObservation initial;
            int mode_change;
            FpObservation dirty;
            FpObservation reset;
            std::thread::id thread;
        };

        const WorldOwner world;
        const RestoreFpEnvironment restore;
        const FlushSubnormals flush;
        REQUIRE(std::fesetround(FE_UPWARD) == 0);
        check_caller_fp(observe_fp());

        std::promise<WorkerObservation> observation;
        auto completed = observation.get_future();
        auto pool = khaoz::physics::make_worker_pool(1);
        const auto job = pool->CreateJob("Physics FP probe", JPH::Color::sWhite, [&observation] {
            const auto initial = observe_fp();
            const FlushSubnormals worker_flush;
            const auto mode_change = std::fesetround(FE_UPWARD);
            const auto dirty = observe_fp();
            khaoz::physics::initialize_worker_fp(0);
            observation.set_value({initial, mode_change, dirty, observe_fp(), std::this_thread::get_id()});
        });
        REQUIRE(job.IsValid());
        const auto worker = completed.get();
        CHECK(worker.thread != std::this_thread::get_id());
        CHECK(worker.mode_change == 0);
        check_caller_fp(worker.dirty);
        check_solver_fp(worker.initial);
        check_solver_fp(worker.reset);
        check_caller_fp(observe_fp());
    }

    TEST_CASE("AbiExceptionTranslationRestoresTheCallersFpEnvironment") {
        const WorldOwner world;
        const RestoreFpEnvironment restore;
        const FlushSubnormals flush;
        REQUIRE(std::fesetround(FE_UPWARD) == 0);
        check_caller_fp(observe_fp());

        const std::array operations{khaoz_operation{KHAOZ_OP_ADD_STATIC_BOX, 0, sizeof(khaoz_static_box)}};
        std::array<khaoz_operation_result, 1> results{};
        khaoz_operation_error error{};
        FpObservation inside{};
        khaoz_status status;
        {
            const RefuseJoltAllocation fault(inside);
            status = apply(world.token, box(10), operations, results, error);
        }
        CHECK(status == KHAOZ_ERROR_OUT_OF_MEMORY);
        check_solver_fp(inside);
        check_caller_fp(observe_fp());
        add(world.token, 10);
    }

} // TEST_SUITE
