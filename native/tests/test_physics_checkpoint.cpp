#include <doctest/doctest.h>

#include "khaoz/khaoz_checkpoint.h"
#include "khaoz/khaoz_dynamics.h"
#include "physics/checkpoint/checkpoint_archive.hpp"

#include <algorithm>
#include <array>
#include <cstdlib>
#include <memory_resource>
#include <new>
#include <vector>

namespace {

class FailingWriterAllocation {
  public:
    FailingWriterAllocation(const khaoz_counts& counts, bool header) : counts_(counts), header_(header) {
        active = this;
    }
    ~FailingWriterAllocation() { active = nullptr; }
    FailingWriterAllocation(const FailingWriterAllocation&) = delete;
    FailingWriterAllocation& operator=(const FailingWriterAllocation&) = delete;

    static bool should_fail() { return active && (active->counts_.required != 0) == active->header_; }

  private:
    static thread_local const FailingWriterAllocation* active;
    const khaoz_counts& counts_;
    bool header_;
};

thread_local const FailingWriterAllocation* FailingWriterAllocation::active = nullptr;

} // namespace

void* operator new(std::size_t size) {
    if (FailingWriterAllocation::should_fail())
        throw std::bad_alloc{};
    // NOLINTNEXTLINE(cppcoreguidelines-avoid-malloc): The checkpoint test executable replaces scalar allocation.
    if (void* memory = std::malloc(size == 0 ? 1 : size))
        return memory;
    throw std::bad_alloc{};
}

void operator delete(void* memory) noexcept {
    // NOLINTNEXTLINE(cppcoreguidelines-avoid-malloc): Match the test executable's scalar allocation.
    std::free(memory);
}

void operator delete(void* memory, std::size_t) noexcept { ::operator delete(memory); }

namespace {

class CheckpointWorld {
  public:
    CheckpointWorld() {
        const khaoz_world_desc desc{sizeof(desc), khaoz_native_abi_version(), {}, 16, 64, 64,
                                    1024 * 1024,  KHAOZ_WORKER_SINGLE};
        REQUIRE(khaoz_physics_world_create(&desc, &token) == KHAOZ_OK);
    }
    explicit CheckpointWorld(khaoz_token restored) : token(restored) {}
    ~CheckpointWorld() { khaoz_physics_world_destroy(token); }
    CheckpointWorld(const CheckpointWorld&) = delete;
    CheckpointWorld& operator=(const CheckpointWorld&) = delete;

    khaoz_token add_box(uint64_t logical_id) const;

    template <class T> khaoz_token apply(uint32_t tag, const T& payload) const {
        const khaoz_operation operation{tag, 0, sizeof(payload)};
        khaoz_operation_result result{};
        khaoz_operation_error error{};
        const khaoz_batch_view batch{&operation, &payload, &result, 1, sizeof(payload), 1};
        REQUIRE(khaoz_physics_apply(token, &batch, &error) == KHAOZ_OK);
        return result.token;
    }

    khaoz_token token{};
};

std::vector<uint8_t> read_checkpoint(khaoz_token world) {
    khaoz_counts counts{};
    REQUIRE(khaoz_physics_checkpoint_read(world, nullptr, 0, &counts) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
    std::vector<uint8_t> bytes(counts.required);
    REQUIRE(khaoz_physics_checkpoint_read(world, bytes.data(), uint32_t(bytes.size()), &counts) == KHAOZ_OK);
    REQUIRE(counts.written == bytes.size());
    return bytes;
}

khaoz_token CheckpointWorld::add_box(uint64_t logical_id) const {
    const khaoz_static_box box{logical_id, {1, 1, 1}, {{}, {0, 0, 0, 1}}, 1, 0};
    return apply(KHAOZ_OP_ADD_STATIC_BOX, box);
}

khaoz_token restore_world(const std::vector<uint8_t>& checkpoint) {
    khaoz_token token = 0;
    REQUIRE(khaoz_physics_checkpoint_restore(checkpoint.data(), uint32_t(checkpoint.size()), &token) == KHAOZ_OK);
    return token;
}

void check_same_placement(const khaoz_leaf_evidence& actual, const khaoz_leaf_evidence& expected) {
    const auto coordinates = [](const khaoz_pose& pose) {
        const auto& [x, y, z] = pose.position;
        const auto& [qx, qy, qz, qw] = pose.orientation;
        return std::array{x, y, z, qx, qy, qz, qw};
    };
    CHECK(coordinates(actual.bounds.pose) == coordinates(expected.bounds.pose));
    CHECK(actual.authored_drift == expected.authored_drift);
}

struct CheckpointSections {
    std::span<uint8_t> payload;
    std::span<uint8_t> digest;
};

CheckpointSections checkpoint_sections(std::vector<uint8_t>& bytes) {
    using namespace khaoz::physics;
    const std::span packet(bytes);
    constexpr size_t footer = sizeof(uint32_t) + sizeof(uint64_t);
    std::span<uint8_t> payload, digest;
    for (size_t offset = 2 * sizeof(uint32_t); offset + footer < packet.size(); ++offset) {
        const auto candidate = packet.subspan(offset + footer);
        CheckpointReader header(packet.subspan(offset, footer));
        uint32_t length{};
        uint64_t hash{};
        header(length, hash);
        if (length == candidate.size() && hash == checkpoint_checksum(candidate)) {
            payload = candidate;
            digest = packet.subspan(offset + sizeof(length), sizeof(hash));
            break;
        }
    }
    REQUIRE_FALSE(payload.empty());
    return {payload, digest};
}

class FailingRecorderAllocation final : public std::pmr::memory_resource {
  public:
    FailingRecorderAllocation() : previous_(std::pmr::set_default_resource(this)) {}
    ~FailingRecorderAllocation() override { std::pmr::set_default_resource(previous_); }
    FailingRecorderAllocation(const FailingRecorderAllocation&) = delete;
    FailingRecorderAllocation& operator=(const FailingRecorderAllocation&) = delete;

  private:
    // The global recorder prefix is 17 bytes. This allocation occurs as Jolt saves a body's state.
    void* do_allocate(size_t bytes, size_t alignment) override {
        if (bytes >= 32)
            throw std::bad_alloc{};
        return previous_->allocate(bytes, alignment);
    }

    void do_deallocate(void* data, size_t bytes, size_t alignment) override {
        previous_->deallocate(data, bytes, alignment);
    }

    bool do_is_equal(const std::pmr::memory_resource& other) const noexcept override { return this == &other; }

    std::pmr::memory_resource* previous_;
};

} // namespace

TEST_SUITE("physics_checkpoint") {
    TEST_CASE("CheckpointRebindRejectsPostCaptureAllocation") {
        const CheckpointWorld source;
        const auto bytes = read_checkpoint(source.token);
        khaoz_token restored = 0;
        REQUIRE(khaoz_physics_checkpoint_restore(bytes.data(), uint32_t(bytes.size()), &restored) == KHAOZ_OK);
        const CheckpointWorld candidate(restored);
        const auto source_body = source.add_box(11);
        const auto restored_body = candidate.add_box(42);

        auto rebound = restored_body;
        CHECK(khaoz_physics_checkpoint_rebind(restored, source_body, &rebound) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(khaoz_physics_checkpoint_failure() == KHAOZ_CHECKPOINT_SOURCE_NOT_CAPTURED);
        CHECK(rebound == 0);
    }

    TEST_CASE("OnlyLiveRestoredShapesExposeBoundedAuthoredInput") {
        const CheckpointWorld source;
        const khaoz_shape_leaf_desc leaf{KHAOZ_SHAPE_BOX, 0, 0, 0, 0, {{}, {0, 0, 0, 1}}, {1, 2, 3}};
        const khaoz_shape_desc desc{&leaf, nullptr, nullptr, 1, 0, 0};
        const khaoz_body_install body{11, {{}, {0, 0, 0, 1}}, KHAOZ_MOBILITY_STATIC, 1, 1, 0, 0};
        khaoz_installed_shape installed{};
        khaoz_operation_error error{};
        REQUIRE(khaoz_physics_install_shape(source.token, &desc, &body, &installed, &error) == KHAOZ_OK);
        khaoz_shape_leaf_desc row{};
        khaoz_counts counts{};
        CHECK(khaoz_physics_checkpoint_shape(source.token, installed.shape, KHAOZ_CHECKPOINT_SHAPE_LEAF, &row, 1,
                                             &counts) == KHAOZ_ERROR_STALE_HANDLE);
        const auto bytes = read_checkpoint(source.token);
        khaoz_token restored = 0;
        REQUIRE(khaoz_physics_checkpoint_restore(bytes.data(), uint32_t(bytes.size()), &restored) == KHAOZ_OK);
        const CheckpointWorld candidate(restored);
        khaoz_token shape = 0;
        REQUIRE(khaoz_physics_checkpoint_rebind(candidate.token, installed.shape, &shape) == KHAOZ_OK);
        row.kind = KHAOZ_SHAPE_SPHERE;
        constexpr uint32_t unknown_kind = 256 + KHAOZ_CHECKPOINT_SHAPE_LEAF;
        CHECK(khaoz_physics_checkpoint_shape(candidate.token, shape, unknown_kind, &row, 1, &counts) ==
              KHAOZ_ERROR_UNSUPPORTED);
        CHECK(counts.written == 0);
        CHECK(row.kind == KHAOZ_SHAPE_SPHERE);
        CHECK(khaoz_physics_checkpoint_shape(candidate.token, shape, KHAOZ_CHECKPOINT_SHAPE_LEAF, &row, 0, &counts) ==
              KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(counts.required == 1);
        CHECK(counts.written == 0);
        CHECK(row.kind == KHAOZ_SHAPE_SPHERE);
        REQUIRE(khaoz_physics_checkpoint_shape(candidate.token, shape, KHAOZ_CHECKPOINT_SHAPE_LEAF, &row, 1, &counts) ==
                KHAOZ_OK);
        CHECK(counts.written == 1);
        CHECK(row.kind == KHAOZ_SHAPE_BOX);
        CHECK(row.parameters.x == leaf.parameters.x);
        CHECK(row.parameters.y == leaf.parameters.y);
        CHECK(row.parameters.z == leaf.parameters.z);
        REQUIRE(khaoz_physics_checkpoint_shape(candidate.token, shape, KHAOZ_CHECKPOINT_SHAPE_VERTEX, nullptr, 0,
                                               &counts) == KHAOZ_OK);
        CHECK(counts.required == 0);
        CHECK(counts.written == 0);
    }

    TEST_CASE("OrderedBoxInstallInARebasedFrameEnclosesItsAbsoluteDisplacement") {
        const CheckpointWorld world;
        constexpr float install_x = 16, far_x = 0x1p30f;
        REQUIRE(khaoz_physics_rebase(world.token, {install_x, 0, 0}) == KHAOZ_OK);
        world.add_box(11);
        REQUIRE(khaoz_physics_rebase(world.token, {far_x, 0, 0}) == KHAOZ_OK);
        khaoz_leaf_evidence row{};
        khaoz_counts counts{};
        REQUIRE(khaoz_physics_read(world.token, 3, KHAOZ_RECORD_LIVE_LEAF_EVIDENCE, &row, 1, &counts) == KHAOZ_OK);
        CHECK(row.authored_drift >= std::abs(double(row.bounds.pose.position.x) + far_x - install_x));

        const CheckpointWorld restored(restore_world(read_checkpoint(world.token)));
        khaoz_leaf_evidence recovered{};
        REQUIRE(khaoz_physics_read(restored.token, 3, KHAOZ_RECORD_LIVE_LEAF_EVIDENCE, &recovered, 1, &counts) ==
                KHAOZ_OK);
        check_same_placement(recovered, row);
    }

    TEST_CASE("DetachedBoxCheckpointBoundsItsReplayAndPreservesSequentialRounding") {
        const CheckpointWorld world;
        REQUIRE(khaoz_physics_rebase(world.token, {16, 0, 0}) == KHAOZ_OK);
        const auto body = world.add_box(11);
        uint64_t pending = 0, completed = 0;
        REQUIRE(khaoz_physics_step_prepare(world.token, 1.0f / 60, 1, &pending) == KHAOZ_OK);
        REQUIRE(khaoz_physics_publish(world.token, pending, 1, &completed) == KHAOZ_OK);
        world.apply(KHAOZ_OP_REMOVE_STATIC, khaoz_remove_static{{body, 0, 0}, 11});
        REQUIRE(khaoz_physics_rebase(world.token, {0x1p30f, 0, 0}) == KHAOZ_OK);
        const auto first_shift = read_checkpoint(world.token);
        const CheckpointWorld control(restore_world(first_shift));
        REQUIRE(khaoz_physics_rebase(control.token, {}) == KHAOZ_OK);
        REQUIRE(khaoz_physics_rebase(world.token, {}) == KHAOZ_OK);
        const auto second_shift = read_checkpoint(world.token);
        CHECK(second_shift.size() <= first_shift.size());
        const CheckpointWorld restored(restore_world(second_shift));

        khaoz_counts counts{};
        khaoz_leaf_evidence expected{}, actual{};
        REQUIRE(khaoz_physics_read(control.token, completed, KHAOZ_RECORD_LEAF_EVIDENCE, &expected, 1, &counts) ==
                KHAOZ_OK);
        REQUIRE(khaoz_physics_read(restored.token, completed, KHAOZ_RECORD_LEAF_EVIDENCE, &actual, 1, &counts) ==
                KHAOZ_OK);
        CHECK(expected.bounds.pose.position.x == 0);
        CHECK(expected.authored_drift >= 16);
        check_same_placement(actual, expected);
    }

    TEST_CASE("RebasedTiltedCylinderRestoresItsInstallationEvidence") {
        const CheckpointWorld source;
        REQUIRE(khaoz_physics_rebase(source.token, {16, 0, 0}) == KHAOZ_OK);
        const khaoz_shape_leaf_desc leaf{KHAOZ_SHAPE_CYLINDER, 0, 0, 0, 0, {{}, {0, 0, 0, 1}}, {0.5f, 2, 0}};
        const khaoz_shape_desc desc{&leaf, nullptr, nullptr, 1, 0, 0};
        const khaoz_body_install body{11, {{}, {0, 0, 0.17364818f, 0.98480775f}}, KHAOZ_MOBILITY_STATIC, 1, 1, 0, 0};
        khaoz_installed_shape installed{};
        khaoz_operation_error error{};
        REQUIRE(khaoz_physics_install_shape(source.token, &desc, &body, &installed, &error) == KHAOZ_OK);
        REQUIRE(khaoz_physics_rebase(source.token, {65552, 0, 0}) == KHAOZ_OK);

        const auto bytes = read_checkpoint(source.token);
        khaoz_token rebound_world = 0;
        REQUIRE(khaoz_physics_checkpoint_restore(bytes.data(), uint32_t(bytes.size()), &rebound_world) == KHAOZ_OK);
        const CheckpointWorld restored(rebound_world);
        khaoz_token rebound_shape = 0;
        REQUIRE(khaoz_physics_checkpoint_rebind(restored.token, installed.shape, &rebound_shape) == KHAOZ_OK);
        khaoz_geometry_leaf original{}, round_trip{};
        khaoz_counts counts{};
        REQUIRE(khaoz_physics_shape_geometry(source.token, installed.shape, KHAOZ_GEOMETRY_LEAF, &original, 1,
                                             &counts) == KHAOZ_OK);
        REQUIRE(khaoz_physics_shape_geometry(restored.token, rebound_shape, KHAOZ_GEOMETRY_LEAF, &round_trip, 1,
                                             &counts) == KHAOZ_OK);
        CHECK(round_trip.max_vertex_error == original.max_vertex_error);

        khaoz_leaf_bounds actual{}, recovered{};
        REQUIRE(khaoz_physics_read(source.token, installed.generation + 1, KHAOZ_RECORD_LIVE_LEAF_BOUNDS, &actual, 1,
                                   &counts) == KHAOZ_OK);
        REQUIRE(khaoz_physics_read(restored.token, installed.generation + 1, KHAOZ_RECORD_LIVE_LEAF_BOUNDS, &recovered,
                                   1, &counts) == KHAOZ_OK);
        CHECK(recovered.pose.position.x == actual.pose.position.x);
        CHECK(recovered.pose.position.y == actual.pose.position.y);
        CHECK(recovered.pose.position.z == actual.pose.position.z);

        khaoz_leaf_evidence far{}, restored_far{};
        REQUIRE(khaoz_physics_read(source.token, installed.generation + 1, KHAOZ_RECORD_LIVE_LEAF_EVIDENCE, &far, 1,
                                   &counts) == KHAOZ_OK);
        REQUIRE(khaoz_physics_read(restored.token, installed.generation + 1, KHAOZ_RECORD_LIVE_LEAF_EVIDENCE,
                                   &restored_far, 1, &counts) == KHAOZ_OK);
        const double z = body.pose.orientation.z, w = body.pose.orientation.w;
        const auto authored_x = -2 * z * w / (z * z + w * w);
        const auto displacement = std::abs(double(actual.pose.position.x) + 65536 - authored_x);
        CHECK(far.authored_drift >= displacement);
        CHECK(restored_far.authored_drift == far.authored_drift);

        REQUIRE(original.max_vertex_error > 0);
        auto inconsistent = bytes;
        const auto [payload, digest] = checkpoint_sections(inconsistent);
        using khaoz::physics::CheckpointWriter;
        CheckpointWriter before, after;
        bool last = false;
        SUBCASE("installation audit") {
            before(uint32_t{1}, original.max_vertex_error);
            after(uint32_t{1}, 0.0f);
        }
        SUBCASE("installation frame") {
            before(body.pose, khaoz_vec3{16, 0, 0});
            after(body.pose, khaoz_vec3{15, 0, 0});
        }
        SUBCASE("current frame") {
            before(installed.generation + 1, khaoz_vec3{65552, 0, 0});
            after(installed.generation + 1, khaoz_vec3{65551, 0, 0});
        }
        SUBCASE("final solver rotation") {
            before(actual.pose.orientation);
            after(khaoz_quat{0, 0, 0, 1});
            last = true;
        }
        auto field = std::ranges::search(payload, before.bytes());
        REQUIRE_FALSE(field.empty());
        for (;;) {
            auto next = std::ranges::search(field.end(), payload.end(), before.bytes().begin(), before.bytes().end());
            if (next.empty())
                break;
            REQUIRE(last);
            field = next;
        }
        std::ranges::copy(after.bytes(), field.begin());
        khaoz::physics::CheckpointWriter sealed;
        sealed(khaoz::physics::checkpoint_checksum(payload));
        std::ranges::copy(sealed.bytes(), digest.begin());
        khaoz_token rejected = 0;
        const auto status =
            khaoz_physics_checkpoint_restore(inconsistent.data(), uint32_t(inconsistent.size()), &rejected);
        const auto reason = khaoz_physics_checkpoint_failure();
        if (rejected != 0)
            CHECK(khaoz_physics_world_destroy(rejected) == KHAOZ_OK);
        CHECK(status == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(reason == KHAOZ_CHECKPOINT_CORRUPT);
        CHECK(rejected == 0);
    }

    TEST_CASE("DetachedStaticRejectsAnInconsistentCheckpointInstallCenter") {
        const CheckpointWorld source;
        constexpr khaoz_vec3 install_origin{16, 0, 0};
        REQUIRE(khaoz_physics_rebase(source.token, install_origin) == KHAOZ_OK);
        const khaoz_shape_leaf_desc leaf{KHAOZ_SHAPE_CYLINDER, 0, 0, 0, 0, {{}, {0, 0, 0, 1}}, {0.5f, 2, 0}};
        const khaoz_shape_desc desc{&leaf, nullptr, nullptr, 1, 0, 0};
        const khaoz_body_install body{11, {{}, {0, 0, 0.17364818f, 0.98480775f}}, KHAOZ_MOBILITY_STATIC, 1, 1, 0, 0};
        khaoz_installed_shape installed{};
        khaoz_operation_error error{};
        REQUIRE(khaoz_physics_install_shape(source.token, &desc, &body, &installed, &error) == KHAOZ_OK);
        khaoz_counts counts{};
        khaoz_leaf_bounds initial{};
        REQUIRE(khaoz_physics_read(source.token, installed.generation, KHAOZ_RECORD_LIVE_LEAF_BOUNDS, &initial, 1,
                                   &counts) == KHAOZ_OK);
        uint64_t pending = 0, completed = 0;
        REQUIRE(khaoz_physics_step_prepare(source.token, 1.0f / 60, 1, &pending) == KHAOZ_OK);
        REQUIRE(khaoz_physics_publish(source.token, pending, 1, &completed) == KHAOZ_OK);
        source.apply(KHAOZ_OP_REMOVE_STATIC, khaoz_remove_static{{installed.body, 0, 0}, body.logical_id});
        REQUIRE(khaoz_physics_rebase(source.token, {65552, 0, 0}) == KHAOZ_OK);

        khaoz_leaf_evidence retained{}, recovered{};
        REQUIRE(khaoz_physics_read(source.token, completed, KHAOZ_RECORD_LEAF_EVIDENCE, &retained, 1, &counts) ==
                KHAOZ_OK);
        auto bytes = read_checkpoint(source.token);
        khaoz_token rebound_world = 0;
        REQUIRE(khaoz_physics_checkpoint_restore(bytes.data(), uint32_t(bytes.size()), &rebound_world) == KHAOZ_OK);
        const CheckpointWorld restored(rebound_world);
        REQUIRE(khaoz_physics_read(restored.token, completed, KHAOZ_RECORD_LEAF_EVIDENCE, &recovered, 1, &counts) ==
                KHAOZ_OK);
        CHECK(recovered.authored_drift == retained.authored_drift);

        const auto [payload, digest] = checkpoint_sections(bytes);
        khaoz::physics::CheckpointWriter original, displaced;
        original(install_origin, initial.pose.position);
        const auto moved = retained.bounds.pose.position;
        SUBCASE("installation centre") { displaced(install_origin, khaoz_vec3{moved.x + 65536, moved.y, moved.z}); }
        SUBCASE("installation frame") { displaced(khaoz_vec3{15, 0, 0}, initial.pose.position); }
        const auto placement = std::ranges::search(payload, original.bytes());
        REQUIRE_FALSE(placement.empty());
        REQUIRE(std::ranges::search(placement.end(), payload.end(), original.bytes().begin(), original.bytes().end())
                    .empty());
        REQUIRE_FALSE(std::ranges::equal(displaced.bytes(), original.bytes()));
        std::ranges::copy(displaced.bytes(), placement.begin());
        khaoz::physics::CheckpointWriter sealed;
        sealed(khaoz::physics::checkpoint_checksum(payload));
        std::ranges::copy(sealed.bytes(), digest.begin());
        khaoz_token rejected = 0;
        const auto status = khaoz_physics_checkpoint_restore(bytes.data(), uint32_t(bytes.size()), &rejected);
        const auto reason = khaoz_physics_checkpoint_failure();
        if (rejected != 0)
            CHECK(khaoz_physics_world_destroy(rejected) == KHAOZ_OK);
        CHECK(status == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(reason == KHAOZ_CHECKPOINT_CORRUPT);
        CHECK(rejected == 0);
    }

    TEST_CASE("RecorderAllocationFailureReleasesJoltBodyLocks") {
        const CheckpointWorld world;
        REQUIRE(world.add_box(11) != 0);
        khaoz_counts counts{};
        khaoz_status failed;
        {
            const FailingRecorderAllocation failure;
            failed = khaoz_physics_checkpoint_read(world.token, nullptr, 0, &counts);
        }

        REQUIRE(failed == KHAOZ_ERROR_OUT_OF_MEMORY);
        REQUIRE(khaoz_physics_checkpoint_failure() == KHAOZ_CHECKPOINT_SAVE_FAILED);
        CHECK(counts.written == 0);
        CHECK(counts.required == 0);
        CHECK_FALSE(read_checkpoint(world.token).empty());
    }

    TEST_CASE("CheckpointWriterFailuresReportSaveFailedAndLeaveDestinationUntouched") {
        const CheckpointWorld world;
        REQUIRE(world.add_box(11) != 0);
        const auto valid = read_checkpoint(world.token);
        constexpr uint8_t sentinel = 137;
        std::vector<uint8_t> destination(valid.size(), sentinel);
        khaoz_counts counts{};
        const auto attempt = [&](bool header) {
            const FailingWriterAllocation failure(counts, header);
            return khaoz_physics_checkpoint_read(world.token, destination.data(), uint32_t(destination.size()),
                                                 &counts);
        };

        khaoz_status status = KHAOZ_OK;
        SUBCASE("topology payload") { status = attempt(false); }
        SUBCASE("header") { status = attempt(true); }

        CHECK(status == KHAOZ_ERROR_OUT_OF_MEMORY);
        CHECK(khaoz_physics_checkpoint_failure() == KHAOZ_CHECKPOINT_SAVE_FAILED);
        CHECK(counts.written == 0);
        CHECK(std::ranges::all_of(destination, [](uint8_t byte) { return byte == sentinel; }));
        CHECK(read_checkpoint(world.token) == valid);
    }

    TEST_CASE("CheckpointRejectsSpringJointTaggedAsAnIncompatibleHinge") {
        const CheckpointWorld source;
        const khaoz_pose identity{{}, {0, 0, 0, 1}};
        const khaoz_shape_leaf_desc leaf{KHAOZ_SHAPE_BOX, 0, 0, 0, 0, identity, {1, 1, 1}};
        const khaoz_shape_desc shape{&leaf, nullptr, nullptr, 1, 0, 0};
        const khaoz_body_install body{71, identity, KHAOZ_MOBILITY_DYNAMIC, 1, 1, 0, 1};
        const khaoz_rigid_motion motion{{}, {}, -1.0f};
        khaoz_installed_shape installed{};
        khaoz_operation_error error{};
        REQUIRE(khaoz_physics_install_dynamic(source.token, &shape, &body, &motion, &installed, &error) == KHAOZ_OK);

        khaoz_constraint_desc constraint{};
        constraint.logical_id = 83;
        constraint.a.body = installed.body;
        constraint.a.axis = {1, 0, 0};
        constraint.b.world_pose = identity;
        SUBCASE("slider with travel") {
            constraint.kind = KHAOZ_CONSTRAINT_SLIDER;
            constraint.minimum = -1;
            constraint.maximum = 2;
            constraint.stiffness = 20;
            constraint.damping_ratio = 0.7f;
        }
        SUBCASE("weld with default spring settings") {
            constraint.kind = KHAOZ_CONSTRAINT_WELD;
            constraint.stiffness = 2;
            constraint.damping_ratio = 1;
        }
        const auto joint = source.apply(KHAOZ_OP_ADD_CONSTRAINT, constraint);
        auto bytes = read_checkpoint(source.token);
        khaoz_token output = 0;
        REQUIRE(khaoz_physics_checkpoint_restore(bytes.data(), uint32_t(bytes.size()), &output) == KHAOZ_OK);
        const CheckpointWorld control(output);
        REQUIRE(control.token != 0);

        using khaoz::physics::checkpoint_checksum;
        using khaoz::physics::CheckpointReader;
        using khaoz::physics::CheckpointWriter;
        const auto [payload, digest] = checkpoint_sections(bytes);
        CheckpointWriter prefix;
        prefix(joint, constraint.logical_id, constraint.a.body, constraint.b.body);
        const auto row = std::ranges::search(payload, prefix.bytes());
        REQUIRE_FALSE(row.empty());
        CHECK(std::ranges::search(row.end(), payload.end(), prefix.bytes().begin(), prefix.bytes().end()).empty());
        const std::span kind_bytes(row.end(), payload.end());
        REQUIRE(kind_bytes.size() >= sizeof(uint32_t));
        CheckpointReader kind_reader(kind_bytes.first(sizeof(uint32_t)));
        uint32_t kind{};
        kind_reader(kind);
        REQUIRE(kind == constraint.kind);
        CheckpointWriter replacement;
        replacement(uint32_t(KHAOZ_CONSTRAINT_HINGE));
        std::ranges::copy(replacement.bytes(), row.end());
        CheckpointWriter sealed;
        sealed(checkpoint_checksum(payload));
        std::ranges::copy(sealed.bytes(), digest.begin());

        output = 0;
        const auto status = khaoz_physics_checkpoint_restore(bytes.data(), uint32_t(bytes.size()), &output);
        const auto reason = khaoz_physics_checkpoint_failure();
        if (output != 0)
            CHECK(khaoz_physics_world_destroy(output) == KHAOZ_OK);
        CHECK(status == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(reason == KHAOZ_CHECKPOINT_CORRUPT);
        CHECK(output == 0);
    }

    TEST_CASE("CheckpointRefusesWrongBuildBeforePublishingAWorld") {
        const CheckpointWorld source;
        khaoz_counts counts{};
        REQUIRE(khaoz_physics_checkpoint_read(source.token, nullptr, 0, &counts) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        REQUIRE(counts.required > 32);
        CHECK(counts.written == 0);
        std::array<uint8_t, 1> sentinel{137};
        CHECK(khaoz_physics_checkpoint_read(source.token, sentinel.data(), 1, &counts) ==
              KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(sentinel[0] == 137);
        REQUIRE(counts.required > 32);
        std::vector<uint8_t> data(counts.required);
        REQUIRE(khaoz_physics_checkpoint_read(source.token, data.data(), uint32_t(data.size()), &counts) == KHAOZ_OK);
        REQUIRE(counts.written == data.size());

        SUBCASE("same build") {
            khaoz_token output = 0;
            REQUIRE(khaoz_physics_checkpoint_restore(data.data(), uint32_t(data.size()), &output) == KHAOZ_OK);
            CHECK(output != source.token);
            CHECK(khaoz_physics_checkpoint_failure() == KHAOZ_CHECKPOINT_NONE);
            CHECK(khaoz_physics_world_destroy(output) == KHAOZ_OK);
        }
        SUBCASE("schema") {
            data[4] = uint8_t(uint32_t(data[4]) ^ 1u);
            khaoz_token output = source.token;
            CHECK(khaoz_physics_checkpoint_restore(data.data(), uint32_t(data.size()), &output) ==
                  KHAOZ_ERROR_UNSUPPORTED);
            CHECK(khaoz_physics_checkpoint_failure() == KHAOZ_CHECKPOINT_WRONG_SCHEMA);
            CHECK(output == 0);
        }
        SUBCASE("build") {
            data[8] = uint8_t(uint32_t(data[8]) ^ 1u);
            khaoz_token output = source.token;
            CHECK(khaoz_physics_checkpoint_restore(data.data(), uint32_t(data.size()), &output) ==
                  KHAOZ_ERROR_UNSUPPORTED);
            CHECK(khaoz_physics_checkpoint_failure() == KHAOZ_CHECKPOINT_WRONG_BUILD);
            CHECK(output == 0);
        }
        SUBCASE("truncated") {
            khaoz_token output = source.token;
            CHECK(khaoz_physics_checkpoint_restore(data.data(), uint32_t(data.size() - 1), &output) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(khaoz_physics_checkpoint_failure() == KHAOZ_CHECKPOINT_TRUNCATED);
            CHECK(output == 0);
        }
        SUBCASE("corrupt") {
            data.back() = uint8_t(uint32_t(data.back()) ^ 1u);
            khaoz_token output = source.token;
            CHECK(khaoz_physics_checkpoint_restore(data.data(), uint32_t(data.size()), &output) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(khaoz_physics_checkpoint_failure() == KHAOZ_CHECKPOINT_CORRUPT);
            CHECK(output == 0);
        }
    }
}
