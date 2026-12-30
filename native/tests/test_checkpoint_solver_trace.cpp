#include <doctest/doctest.h>

#include "physics/checkpoint/checkpoint_archive.hpp"
#include "physics/world/world.hpp"

#include <Jolt/Physics/Collision/Shape/CompoundShape.h>

#include <array>
#include <cmath>
#include <string>
#include <unordered_map>

namespace {

using namespace khaoz::physics;

constexpr khaoz_quat identity_rotation{0, 0, 0, 1};

class TraceWorld {
  public:
    TraceWorld() {
        const khaoz_world_desc desc{sizeof(desc), khaoz_native_abi_version(), {}, 16, 64, 64,
                                    1024 * 1024,  KHAOZ_WORKER_SINGLE};
        REQUIRE(khaoz_physics_world_create(&desc, &token) == KHAOZ_OK);
    }
    explicit TraceWorld(khaoz_token restored) : token(restored) {}
    ~TraceWorld() { khaoz_physics_world_destroy(token); }
    TraceWorld(const TraceWorld&) = delete;
    TraceWorld& operator=(const TraceWorld&) = delete;

    std::shared_ptr<World> owner() const {
        std::shared_ptr<World> result;
        REQUIRE(World::acquire(token, result) == KHAOZ_OK);
        return result;
    }

    khaoz_token add_box(uint64_t logical, khaoz_vec3 position, uint32_t mobility) const {
        const khaoz_shape_leaf_desc leaf{KHAOZ_SHAPE_BOX, 0, 0, 0, 0, {{}, identity_rotation}, {1, 1, 1}};
        const khaoz_shape_desc shape{&leaf, nullptr, nullptr, 1, 0, 0};
        const bool moving = mobility == KHAOZ_MOBILITY_DYNAMIC;
        const khaoz_body_install body{logical, {position, identity_rotation}, mobility, 1, 0, 0, moving ? 1.0f : 0.0f};
        const khaoz_rigid_motion motion{{}, {}, -1.0f};
        khaoz_installed_shape installed{};
        khaoz_operation_error error{};
        const auto status = moving ? khaoz_physics_install_dynamic(token, &shape, &body, &motion, &installed, &error)
                                   : khaoz_physics_install_shape(token, &shape, &body, &installed, &error);
        REQUIRE(status == KHAOZ_OK);
        return installed.body;
    }

    template <class Payload> khaoz_token apply(uint32_t tag, const Payload& payload) const {
        const khaoz_operation operation{tag, 0, sizeof(payload)};
        khaoz_operation_result result{};
        khaoz_operation_error error{};
        const khaoz_batch_view batch{&operation, &payload, &result, 1, sizeof(payload), 1};
        REQUIRE(khaoz_physics_apply(token, &batch, &error) == KHAOZ_OK);
        return result.token;
    }

    void step() const {
        uint64_t pending{};
        uint64_t completed{};
        REQUIRE(khaoz_physics_step_prepare(token, 1.0f / 60.0f, 1, &pending) == KHAOZ_OK);
        REQUIRE(khaoz_physics_publish(token, pending, 1, &completed) == KHAOZ_OK);
    }

    std::vector<uint8_t> trace() const {
        khaoz_counts counts{};
        REQUIRE(khaoz_physics_trace_settings(token, nullptr, 0, &counts) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        std::vector<uint8_t> bytes(counts.required);
        REQUIRE(khaoz_physics_trace_settings(token, bytes.data(), uint32_t(bytes.size()), &counts) == KHAOZ_OK);
        REQUIRE(counts.written == bytes.size());
        return bytes;
    }

    std::vector<std::string> solve_order() const {
        const auto bytes = trace();
        CheckpointReader packet(bytes);
        uint32_t version{};
        packet(version);
        REQUIRE(version == KHAOZ_TRACE_SCHEMA_VERSION);
        std::vector<std::string> result;
        while (!packet.empty()) {
            khaoz_trace_scalar_header row{};
            packet(row.value_bits, row.name_bytes, row.reserved);
            const auto name_bytes = packet.take(row.name_bytes);
            const std::string name(name_bytes.begin(), name_bytes.end());
            if (name.starts_with("solveOrder."))
                result.push_back(name);
        }
        return result;
    }

    khaoz_token checkpoint_restore() const {
        khaoz_counts counts{};
        REQUIRE(khaoz_physics_checkpoint_read(token, nullptr, 0, &counts) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        std::vector<uint8_t> bytes(counts.required);
        REQUIRE(khaoz_physics_checkpoint_read(token, bytes.data(), uint32_t(bytes.size()), &counts) == KHAOZ_OK);
        khaoz_token restored = 0;
        REQUIRE(khaoz_physics_checkpoint_restore(bytes.data(), counts.written, &restored) == KHAOZ_OK);
        return restored;
    }

    JPH::BodyIDVector solver_ids() const {
        JPH::BodyIDVector ids;
        owner()->physics().GetBodies(ids);
        return ids;
    }

    std::vector<uint8_t> contact_state() const {
        CheckpointRecorder state;
        owner()->physics().SaveState(state, JPH::EStateRecorderState::Contacts);
        return {state.bytes().begin(), state.bytes().end()};
    }

    khaoz_token token{};
};

khaoz_token distance_scene(const TraceWorld& world, khaoz_vec3 normal) {
    const auto body = world.add_box(3, {}, KHAOZ_MOBILITY_DYNAMIC);
    khaoz_constraint_desc desc{};
    desc.logical_id = 1;
    desc.a.body = body;
    desc.b.world_pose = {{}, identity_rotation};
    desc.kind = KHAOZ_CONSTRAINT_DISTANCE;
    desc.minimum = desc.maximum = 1;
    desc.stiffness = 30;
    desc.damping_ratio = 1;
    world.apply(KHAOZ_OP_ADD_CONSTRAINT, desc);
    const auto joints = world.owner()->physics().GetConstraints();
    REQUIRE(joints.size() == 1);
    CheckpointRecorder encoded;
    encoded.Write(true);
    encoded.Write(0.0f);
    encoded.Write(to_vec(normal));
    CheckpointRecorder snapshot(encoded.bytes());
    joints.front()->RestoreState(snapshot);
    REQUIRE(snapshot.consumed());
    return body;
}

void corner_scene(const TraceWorld& world, bool reuse_ids) {
    if (reuse_ids) {
        std::array<khaoz_token, 3> temporary{};
        for (size_t i = 0; i < temporary.size(); ++i)
            temporary[i] = world.add_box(11 + i, {}, KHAOZ_MOBILITY_STATIC);
        for (size_t i = temporary.size(); i > 0; --i) {
            const khaoz_remove_static remove{{temporary[i - 1], 0, 0}, 10 + i};
            world.apply(KHAOZ_OP_REMOVE_STATIC, remove);
        }
    }

    world.add_box(1, {0, -1.9f, 0}, KHAOZ_MOBILITY_STATIC);
    world.add_box(2, {1.9f, 0, 0}, KHAOZ_MOBILITY_STATIC);
    world.add_box(3, {}, KHAOZ_MOBILITY_DYNAMIC);
}

} // namespace

TEST_SUITE("physics_checkpoint") {
    TEST_CASE("TraceDistinguishesDistanceNormalsAtCoincidentAnchors") {
        const TraceWorld horizontal;
        const TraceWorld vertical;
        const auto a = distance_scene(horizontal, {1, 0, 0});
        const auto b = distance_scene(vertical, {0, 1, 0});
        const auto before_a = horizontal.trace();
        const auto before_b = vertical.trace();
        horizontal.step();
        vertical.step();
        khaoz_body_record row_a{}, row_b{};
        REQUIRE(khaoz_physics_read_dynamic(horizontal.token, a, &row_a) == KHAOZ_OK);
        REQUIRE(khaoz_physics_read_dynamic(vertical.token, b, &row_b) == KHAOZ_OK);
        CHECK(row_a.pose.position.x != row_b.pose.position.x);
        CHECK(bool(before_a != before_b));
    }

    TEST_CASE("TraceDistinguishesAndRestoresIslandContactOrderAfterIdReuse") {
        const TraceWorld fresh;
        const TraceWorld reused;
        corner_scene(fresh, false);
        corner_scene(reused, true);
        const auto first_ids = fresh.solver_ids();
        const auto reused_ids = reused.solver_ids();
        REQUIRE(first_ids.size() == 3);
        REQUIRE(reused_ids.size() == first_ids.size());
        for (size_t i = 0; i < first_ids.size(); ++i) {
            CHECK(first_ids[i] != reused_ids[i]);
        }

        fresh.step();
        reused.step();
        const auto first_order = fresh.solve_order();
        const auto reused_order = reused.solve_order();
        REQUIRE(first_order.size() == 2);
        REQUIRE(reused_order.size() == 2);
        CHECK(first_order != reused_order);
        const TraceWorld restored(reused.checkpoint_restore());
        CHECK(restored.solver_ids() == reused_ids);
        CHECK(restored.contact_state() == reused.contact_state());
        CHECK(restored.solve_order() == reused_order);
    }

    TEST_CASE("CanonicalTraceDistinguishesNativeBodyIdsAtTheSameTick") {
        const TraceWorld fresh;
        const TraceWorld reused;
        fresh.step();
        reused.step();
        corner_scene(fresh, false);
        corner_scene(reused, true);
        const auto fresh_ids = fresh.solver_ids();
        const auto reused_ids = reused.solver_ids();
        REQUIRE(fresh_ids.size() == 3);
        REQUIRE(reused_ids.size() == fresh_ids.size());
        for (size_t i = 0; i < fresh_ids.size(); ++i) {
            CHECK(fresh_ids[i] != reused_ids[i]);
        }

        CHECK(fresh.trace() != reused.trace());
    }

    TEST_CASE("PartitionPiecesHaveDistinctEngineIdentifiers") {
        constexpr uint32_t sides = 130;
        std::vector<khaoz_vec3> vertices;
        for (uint32_t i = 0; i < sides; ++i) {
            const float angle = float(i) * (2.0f * JPH::JPH_PI / float(sides));
            const float y = 8.0f * std::cos(angle);
            const float z = 8.0f * std::sin(angle);
            vertices.push_back({-1, y, z});
            vertices.push_back({1, y, z});
        }
        const khaoz_shape_leaf_desc leaf{KHAOZ_SHAPE_HULL,        0, uint32_t(vertices.size()), 0, 0,
                                         {{}, identity_rotation}, {}};
        const khaoz_shape_desc desc{&leaf, vertices.data(), nullptr, 1, uint32_t(vertices.size()), 0};
        const TraceWorld world;
        const khaoz_body_install install{1, {{}, identity_rotation}, KHAOZ_MOBILITY_STATIC, 1, 0, 0, 0};
        khaoz_installed_shape installed{};
        khaoz_operation_error error{};
        REQUIRE(khaoz_physics_install_shape(world.token, &desc, &install, &installed, &error) == KHAOZ_OK);
        const auto ids = world.solver_ids();
        REQUIRE(ids.size() == 1);
        const auto* body = world.owner()->physics().GetBodyLockInterfaceNoLock().TryGetBody(ids.front());
        REQUIRE(body);
        REQUIRE(body->GetShape()->GetType() == JPH::EShapeType::Compound);
        const auto& compound = static_cast<const JPH::CompoundShape&>(*body->GetShape());
        REQUIRE(compound.GetNumSubShapes() > 1);
        const auto packed_pieces = [](const JPH::CompoundShape& shape) {
            std::unordered_map<uint32_t, uint32_t> result;
            for (uint32_t i = 0; i < shape.GetNumSubShapes(); ++i) {
                const auto id = shape.GetCompoundUserData(i);
                const auto key = shape.GetSubShapeIDFromIndex(int(i), {}).GetID().GetValue();
                CHECK(id != 0);
                CHECK(result.emplace(id, key).second);
            }
            return result;
        };
        const auto original_keys = packed_pieces(compound);
        const TraceWorld restored(world.checkpoint_restore());
        REQUIRE(restored.solver_ids() == ids);
        const auto* restored_body = restored.owner()->physics().GetBodyLockInterfaceNoLock().TryGetBody(ids.front());
        REQUIRE(restored_body);
        REQUIRE(restored_body->GetShape()->GetType() == JPH::EShapeType::Compound);
        const auto& restored_shape = static_cast<const JPH::CompoundShape&>(*restored_body->GetShape());
        CHECK(bool(packed_pieces(restored_shape) == original_keys));
    }
}
