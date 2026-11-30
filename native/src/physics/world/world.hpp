#pragma once

#include "handle_table.hpp"
#include "khaoz/khaoz_checkpoint.h"
#include "khaoz/khaoz_cloth.h"
#include "physics/checkpoint/checkpoint_body_order.hpp"
#include "physics/dynamics/constraint_entry.hpp"

#include <Jolt/Jolt.h>

#include <Jolt/Core/TempAllocator.h>
#include <Jolt/Physics/Collision/ContactListener.h>
#include <Jolt/Physics/PhysicsSystem.h>

#include <atomic>
#include <memory>
#include <mutex>
#include <shared_mutex>
#include <string>
#include <unordered_map>
#include <vector>

namespace khaoz::physics {

class CheckpointReader;
class CheckpointWriter;
class WorldRuntime;
struct WearableCloth;
class CosmeticContacts;
WorldRuntime& runtime();

inline JPH::Vec3 to_vec(khaoz_vec3 value) noexcept { return {value.x, value.y, value.z}; }
inline khaoz_vec3 from_vec(JPH::Vec3Arg value) noexcept { return {value.GetX(), value.GetY(), value.GetZ()}; }
bool finite(khaoz_vec3 value) noexcept;

inline constexpr JPH::ObjectLayer static_layer = 0;
inline constexpr JPH::ObjectLayer moving_layer = 1;
inline constexpr JPH::ObjectLayer cloth_layer = 2;
inline constexpr JPH::ObjectLayer cloth_support_layer = 3;

class WorldLayers final : public JPH::BroadPhaseLayerInterface,
                          public JPH::ObjectVsBroadPhaseLayerFilter,
                          public JPH::ObjectLayerPairFilter {
  public:
    JPH::uint GetNumBroadPhaseLayers() const override { return 4; }
    JPH::BroadPhaseLayer GetBroadPhaseLayer(JPH::ObjectLayer layer) const override {
        return JPH::BroadPhaseLayer(JPH::BroadPhaseLayer::Type(layer));
    }
    bool ShouldCollide(JPH::ObjectLayer a, JPH::BroadPhaseLayer b) const override {
        return ShouldCollide(a, static_cast<JPH::ObjectLayer>(b.GetValue()));
    }
    // The collision pair is symmetric. NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
    bool ShouldCollide(JPH::ObjectLayer a, JPH::ObjectLayer b) const override {
        if (a == cloth_support_layer || b == cloth_support_layer)
            return a == cloth_layer || b == cloth_layer;
        if (a == cloth_layer || b == cloth_layer)
            return a != b;
        return a == moving_layer || b == moving_layer;
    }
#if defined(JPH_EXTERNAL_PROFILE) || defined(JPH_PROFILE_ENABLED)
    const char* GetBroadPhaseLayerName(JPH::BroadPhaseLayer layer) const override {
        switch (layer.GetValue()) {
        case static_layer:
            return "Static";
        case cloth_layer:
            return "Cloth";
        case cloth_support_layer:
            return "ClothSupport";
        default:
            return "Moving";
        }
    }
#endif
};

class StepScratch final : public JPH::TempAllocator {
  public:
    explicit StepScratch(uint32_t capacity) : arena_(capacity) {}
    void* Allocate(JPH::uint size) override;
    void Free(void* address, JPH::uint size) override;
    bool exceeded() const noexcept { return exceeded_.load(std::memory_order_relaxed); }

  private:
    JPH::TempAllocatorImpl arena_;
    JPH::TempAllocatorMalloc fallback_;
    std::atomic<bool> exceeded_ = false;
};

struct SolveContact {
    uint32_t step;
    uint32_t island;
    uint32_t order;
    uint32_t shape_a;
    uint32_t shape_b;
    uint64_t body_a;
    uint64_t body_b;
    uint64_t island_candidate;
};

class ContactCollector final : public JPH::ContactListener {
  public:
    void begin(size_t limit);
    void begin_solve_order(size_t limit);
    bool copy_solve_order(CostVector<SolveContact>& records) const;
    bool copy_to(CostVector<khaoz_contact_record>& records) const;

  private:
    void OnContactAdded(const JPH::Body& a, const JPH::Body& b, const JPH::ContactManifold& manifold,
                        JPH::ContactSettings& settings) override;
    void OnContactPersisted(const JPH::Body& a, const JPH::Body& b, const JPH::ContactManifold& manifold,
                            JPH::ContactSettings& settings) override;
    void record(const JPH::Body& a, const JPH::Body& b, const JPH::ContactManifold& manifold) noexcept;
    void OnContactSolveOrder(uint32_t step, uint32_t island, uint32_t order, const JPH::Body& a, const JPH::Body& b,
                             const JPH::SubShapeID& shape_a, const JPH::SubShapeID& shape_b) noexcept override;

    std::unique_ptr<khaoz_contact_record[]> storage_;
    size_t capacity_ = 0;
    size_t limit_ = 0;
    std::atomic<uint64_t> next_ = 0;
    CostVector<SolveContact> solve_order_;
    std::atomic<size_t> next_solve_contact_ = 0;
};

struct BodyEntry {
    JPH::BodyID id;
    uint64_t logical_id = 0;
    PreparedShape shape;
    uint32_t layer_mask = 0;
    float sleep_threshold = -1;
    float mass = 0;
    uint64_t insertion_order = 0;
    bool cosmetic = false;

    PlacedGeometry place(const JPH::Body& body, khaoz_token token) const;
};

bool capture_body_record(const JPH::Body& body, khaoz_body_record& record);

enum class RecordKind : uint8_t {
    unsupported = 0,
    body = KHAOZ_RECORD_BODY,
    contact = KHAOZ_RECORD_CONTACT,
    leaf_bounds = KHAOZ_RECORD_LEAF_BOUNDS,
    live_leaf_bounds = KHAOZ_RECORD_LIVE_LEAF_BOUNDS
};

class World {
  public:
    World(uint32_t identity, const khaoz_world_desc& desc);
    ~World();
    JPH::PhysicsSystem& physics() noexcept { return physics_; }
    khaoz_status apply(const khaoz_batch_view& batch, khaoz_operation_error& error);
    khaoz_status prepare(float dt, uint32_t collision_steps, uint64_t& pending);
    khaoz_status publish(uint64_t pending, bool accept, uint64_t& completed);
    khaoz_status read(uint64_t tick, RecordKind record_kind, void* dst, uint32_t cap, khaoz_counts& counts) const;

    khaoz_status install_shape(const khaoz_shape_desc& desc, const BodyInstall& install, khaoz_installed_shape& result,
                               khaoz_operation_error& error, const khaoz_rigid_motion* motion = nullptr);
    khaoz_token install_body(const PreparedShape& shape, const BodyInstall& install,
                             const khaoz_rigid_motion* motion = nullptr);
    khaoz_status move_kinematic(khaoz_token token, const khaoz_pose& pose, float dt);
    khaoz_status shape_geometry(khaoz_token shape, GeometryRecordKind kind, void* dst, uint32_t cap,
                                khaoz_counts& counts) const;
    khaoz_status query(const khaoz_selection& selection, std::span<const khaoz_query> requests, khaoz_query_result* dst,
                       uint32_t cap, khaoz_counts& counts) const;

    khaoz_status read_dynamic(khaoz_token token, khaoz_body_record& record) const;
    khaoz_status rebase(khaoz_vec3 new_origin);
    khaoz_status preview_rebase(khaoz_vec3 new_origin, khaoz_leaf_bounds* dst, uint32_t cap,
                                khaoz_counts& counts) const;

    khaoz_status read_checkpoint(uint8_t* dst, uint32_t cap, khaoz_counts& counts,
                                 khaoz_checkpoint_failure_reason& failure) const;
    khaoz_status rebind_checkpoint(khaoz_token source, khaoz_token& rebound,
                                   khaoz_checkpoint_failure_reason& failure) const;
    khaoz_status read_trace_settings(uint8_t* dst, uint32_t cap, khaoz_counts& counts) const;
    static khaoz_status restore_checkpoint(std::span<const uint8_t> bytes, khaoz_token& token,
                                           khaoz_checkpoint_failure_reason& failure);
    khaoz_status bind_cloth(const khaoz_cloth_bind_desc& desc, khaoz_token& token);
    khaoz_status pose_cloth(khaoz_token token, const khaoz_cloth_pose_batch& pose);
    khaoz_status read_cloth(khaoz_token token, khaoz_cloth_vertex* dst, uint64_t generation, khaoz_counts& counts,
                            uint32_t cap) const;
    khaoz_status reset_cloth(khaoz_token token, const khaoz_cloth_reset_desc& desc);
    khaoz_status release_cloth(khaoz_token token);
    khaoz_status correct_cloth(khaoz_token token, std::span<const khaoz_vec3> positions, uint64_t generation,
                               std::span<const khaoz_cloth_face_response> response = {});
    khaoz_status reject_cloth_tick(khaoz_token token, uint64_t generation);
    khaoz_status remove_cloth_support(khaoz_token token);

    static khaoz_status create(const khaoz_world_desc& desc, khaoz_token& token);
    static khaoz_status destroy(khaoz_token token);
    static khaoz_status acquire(khaoz_token token, std::shared_ptr<World>& world);
    std::shared_mutex mutex;
    bool destroyed = false;

  private:
    static khaoz_status construct(const khaoz_world_desc& desc, std::shared_ptr<World>& world,
                                  uint32_t unavailable_identity = 0);
    static void register_world(std::shared_ptr<World> world, khaoz_token& token);
    void save_topology(CheckpointWriter& out) const;
    void restore_topology(CheckpointReader& in);
    void save_bodies(CheckpointWriter& out) const;
    void restore_bodies(CheckpointReader& in);
    void save_constraints(CheckpointWriter& out) const;
    void restore_constraints(CheckpointReader& in);
    void save_tick(CheckpointWriter& out) const;
    void restore_tick(CheckpointReader& in);
    khaoz_token checkpoint_token(khaoz_token source) const noexcept;

    khaoz_status apply_single_velocity(const khaoz_batch_view& batch, khaoz_operation_error& error);
    khaoz_status apply_single_target(const khaoz_batch_view& batch, khaoz_operation_error& error);
    void prepare_rigid_response();
    void finish_rigid_response();
    void update_drives(float dt);
    void remove_constraint(const ConstraintEntry& entry);
    void remove_body_constraints(khaoz_token body);
    khaoz_status check_cloth_supports(std::span<const khaoz_cloth_support> supports, bool moving) const;
    khaoz_status start_cloth_tick(float dt, uint32_t collision_steps);
    bool capture_cloth_tick();
    bool owns_pending_tick() const noexcept;
    void finish_cloth_tick(bool accept) noexcept;
    khaoz_status update(float dt, uint32_t collision_steps);
    bool capture_bodies();
    bool capture_solve_order();
    bool capture_leaves(CostLeafBounds& records, uint64_t generation,
                        CostVector<PlacedGeometry>* placements = nullptr) const;
    khaoz_status capture_rebased_leaves(JPH::Vec3Arg delta, CostLeafBounds& records, JPH::BodyIDVector* ids) const;
    const BodyEntry* find_body(uint64_t logical_id) const noexcept;

    struct Tick {
        uint64_t id = 0;
        CostVector<khaoz_body_record> bodies;
        CostVector<khaoz_contact_record> contacts;
        CostVector<CostString> solve_order;
        size_t solve_order_count = 0;

        auto solved_contacts() const noexcept { return std::span(solve_order).first(solve_order_count); }
        CostLeafBounds leaves;
        CostVector<PlacedGeometry> leaf_placements;
    };

    WorldRuntime& runtime_;
    WorldLayers layers_;
    StepScratch scratch_;
    ContactCollector contacts_;
    JPH::PhysicsSystem physics_;
    HandleTable<BodyEntry, HandleKind::body> bodies_;
    std::unordered_map<uint64_t, khaoz_token> logical_ids_;
    std::vector<PartitionedBody> partitioned_bodies_;
    HandleTable<std::shared_ptr<ConstraintEntry>, HandleKind::constraint> constraints_;
    khaoz_vec3 origin_{};
    CostVector<std::pair<JPH::BodyID, JPH::Vec3>> incoming_bounces_;
    uint32_t identity_;
    HandleTable<std::shared_ptr<WearableCloth>, HandleKind::cloth> cloth_{identity_};
    std::vector<std::shared_ptr<WearableCloth>> wearable_cloth_;
    std::shared_ptr<CosmeticContacts> cloth_contacts_;
    uint64_t generation_ = 0;
    JPH::BodyIDVector body_ids_;
    uint32_t body_capacity_;
    khaoz_world_desc descriptor_;
    CheckpointBodyOrder body_order_;
    uint64_t next_body_order_ = 0;
    uint32_t checkpoint_source_ = 0;
    std::unordered_map<khaoz_token, khaoz_token> checkpoint_bindings_;
    uint32_t contact_capacity_;
    uint32_t worker_mode_;
    bool faulted_ = false;
    struct SolveIsland {
        std::pair<uint32_t, uint64_t> key;
        size_t first;
        size_t count;
    };

    CostVector<SolveContact> solve_rows_;
    CostVector<SolveIsland> solve_islands_;
    Tick completed_;
    Tick pending_;
    uint64_t writer_ = 0;
};

} // namespace khaoz::physics
