#pragma once

#include "handle_table.hpp"
#include "khaoz/khaoz_checkpoint.h"
#include "physics/checkpoint/checkpoint_body_order.hpp"
#include "physics/dynamics/constraint_entry.hpp"
#include "physics/shapes/shape_store.hpp"
#include "step_scratch.hpp"

#include <Jolt/Physics/Collision/ContactListener.h>
#include <Jolt/Physics/PhysicsSystem.h>

#include <atomic>
#include <memory>
#include <mutex>
#include <optional>
#include <shared_mutex>
#include <string>
#include <unordered_map>
#include <vector>

namespace khaoz::physics {

class CheckpointReader;
class CheckpointWriter;
class WorldRuntime;
WorldRuntime& runtime();

inline JPH::Vec3 to_vec(khaoz_vec3 value) noexcept { return {value.x, value.y, value.z}; }
inline khaoz_vec3 from_vec(JPH::Vec3Arg value) noexcept { return {value.GetX(), value.GetY(), value.GetZ()}; }
bool finite(khaoz_vec3 value) noexcept;

inline constexpr JPH::ObjectLayer static_layer = 0;
inline constexpr JPH::ObjectLayer moving_layer = 1;

class WorldLayers final : public JPH::BroadPhaseLayerInterface,
                          public JPH::ObjectVsBroadPhaseLayerFilter,
                          public JPH::ObjectLayerPairFilter {
  public:
    JPH::uint GetNumBroadPhaseLayers() const override { return 2; }
    JPH::BroadPhaseLayer GetBroadPhaseLayer(JPH::ObjectLayer layer) const override {
        return JPH::BroadPhaseLayer(JPH::BroadPhaseLayer::Type(layer));
    }
    bool ShouldCollide(JPH::ObjectLayer a, JPH::BroadPhaseLayer b) const override {
        return ShouldCollide(a, static_cast<JPH::ObjectLayer>(b.GetValue()));
    }
    // The collision pair is symmetric. NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
    bool ShouldCollide(JPH::ObjectLayer a, JPH::ObjectLayer b) const override {
        return a == moving_layer || b == moving_layer;
    }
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
    bool copy_solve_order(std::vector<SolveContact>& records) const;
    bool copy_to(std::vector<khaoz_contact_record>& records) const;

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
    std::vector<SolveContact> solve_order_;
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
    std::shared_ptr<const InstallPlacement> installation;

    PlacedGeometry place(const JPH::Body& body, khaoz_token token) const;
};

bool capture_body_record(const JPH::Body& body, khaoz_body_record& record);

enum class RecordKind : uint8_t {
    unsupported = 0,
    body = KHAOZ_RECORD_BODY,
    live_origin = KHAOZ_RECORD_LIVE_ORIGIN,
    contact = KHAOZ_RECORD_CONTACT,
    leaf_bounds = KHAOZ_RECORD_LEAF_BOUNDS,
    live_leaf_bounds = KHAOZ_RECORD_LIVE_LEAF_BOUNDS,
    leaf_evidence = KHAOZ_RECORD_LEAF_EVIDENCE,
    live_leaf_evidence = KHAOZ_RECORD_LIVE_LEAF_EVIDENCE,
    rebase_leaf_evidence = KHAOZ_RECORD_REBASE_LEAF_EVIDENCE,
};

enum class CheckpointShapeRecord : uint8_t {
    leaf = KHAOZ_CHECKPOINT_SHAPE_LEAF,
    vertex = KHAOZ_CHECKPOINT_SHAPE_VERTEX,
    index = KHAOZ_CHECKPOINT_SHAPE_INDEX,
};

struct RebaseReadback {
    std::span<khaoz_body_record> bodies;
    std::span<khaoz_contact_record> contacts;
};

class World {
  public:
    World(uint32_t identity, const khaoz_world_desc& desc, StepArenaMemory arena);
    ~World();
    JPH::PhysicsSystem& physics() noexcept { return physics_; }
    khaoz_status apply(const khaoz_batch_view& batch, khaoz_operation_error& error);
    khaoz_status prepare(float dt, uint32_t collision_steps, uint64_t& pending);
    khaoz_status publish(uint64_t pending, bool accept, uint64_t& completed);
    khaoz_status read(uint64_t tick, RecordKind record_kind, void* dst, uint32_t cap, khaoz_counts& counts) const;

    khaoz_status install_shape(const khaoz_shape_desc& desc, const BodyInstall& install, khaoz_installed_shape& result,
                               khaoz_operation_error& error, const khaoz_rigid_motion* motion = nullptr);
    khaoz_status read_dynamic(khaoz_token token, khaoz_body_record& record) const;
    khaoz_status preview_rebase(khaoz_vec3 new_origin, khaoz_leaf_bounds* dst, uint32_t cap,
                                khaoz_counts& counts) const;
    khaoz_status rebase(khaoz_vec3 new_origin, const RebaseReadback* readback = nullptr);
    khaoz_status shape_geometry(khaoz_token shape, GeometryRecordKind kind, void* dst, uint32_t cap,
                                khaoz_counts& counts) const;
    khaoz_status query(const khaoz_selection& selection, std::span<const khaoz_query> requests, khaoz_query_result* dst,
                       uint32_t cap, khaoz_counts& counts) const;

    khaoz_status read_checkpoint(uint8_t* dst, uint32_t cap, khaoz_counts& counts,
                                 khaoz_checkpoint_failure_reason& failure) const;
    khaoz_status rebind_checkpoint(khaoz_token source, khaoz_token& rebound,
                                   khaoz_checkpoint_failure_reason& failure) const;
    khaoz_status read_trace_settings(uint8_t* dst, uint32_t cap, khaoz_counts& counts) const;
    static khaoz_status restore_checkpoint(std::span<const uint8_t> bytes, khaoz_token& token,
                                           khaoz_checkpoint_failure_reason& failure);
    khaoz_status validate_checkpoint_body(const khaoz_checkpoint_body_binding& binding) const;
    khaoz_status checkpoint_shape(khaoz_token shape, CheckpointShapeRecord kind, void* dst, uint32_t cap,
                                  khaoz_counts& counts) const;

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
    struct StaticCheckpointPose {
        JPH::BodyID id;
        khaoz_vec3 body_position;
        khaoz_vec3 center;
        JPH::Quat rotation;
    };
    void restore_topology(CheckpointReader& in, std::vector<StaticCheckpointPose>& statics);
    void save_bodies(CheckpointWriter& out) const;
    void restore_bodies(CheckpointReader& in, std::vector<StaticCheckpointPose>& statics);
    void save_constraints(CheckpointWriter& out) const;
    void restore_constraints(CheckpointReader& in);
    bool restored_spring_motors_match() const;
    void save_tick(CheckpointWriter& out) const;
    void restore_tick(CheckpointReader& in);
    khaoz_token checkpoint_token(khaoz_token source) const noexcept;
    khaoz_status update(float dt, uint32_t collision_steps);
    void maintain_broad_phase_after_add();
    khaoz_status apply_single_velocity(const khaoz_batch_view& batch, khaoz_operation_error& error);
    khaoz_status apply_single_target(const khaoz_batch_view& batch, khaoz_operation_error& error);
    void prepare_rigid_response();
    void finish_rigid_response();
    void update_drives(float dt);
    void remove_constraint(const ConstraintEntry& entry);
    void remove_body_constraints(khaoz_token body);
    bool capture_bodies();
    bool capture_solve_order();
    bool capture_leaves(std::vector<khaoz_leaf_evidence>& records, uint64_t generation,
                        std::vector<PlacedGeometry>* placements = nullptr) const;
    khaoz_status stage_rebased_bodies(khaoz_vec3 origin, JPH::Vec3Arg delta, JPH::BodyIDVector* ids,
                                      std::vector<khaoz_leaf_evidence>* leaves) const;
    khaoz_status preview_rebase_rows(khaoz_vec3 origin, std::vector<khaoz_leaf_evidence>& leaves) const;
    const BodyEntry* find_body(uint64_t logical_id) const noexcept;
    khaoz_token install_body(const PreparedShape& shape, const BodyInstall& install, const khaoz_rigid_motion* motion);

    struct Tick {
        uint64_t id = 0;
        std::vector<khaoz_body_record> bodies;
        std::vector<khaoz_contact_record> contacts;
        std::vector<std::string> solve_order;
        size_t solve_order_count = 0;

        auto solved_contacts() const noexcept { return std::span(solve_order).first(solve_order_count); }
        std::vector<khaoz_leaf_evidence> leaves;
        std::vector<PlacedGeometry> leaf_placements;
    };

    WorldRuntime& runtime_;
    WorldLayers layers_;
    StepScratch scratch_;
    ContactCollector contacts_;
    JPH::PhysicsSystem physics_;
    HandleTable<BodyEntry, HandleKind::body> bodies_;
    HandleTable<std::shared_ptr<ConstraintEntry>, HandleKind::constraint> constraints_;
    khaoz_vec3 origin_{};
    khaoz_vec3 tick_origin_{};
    std::optional<khaoz_vec3> tick_rebase_;
    std::vector<std::pair<JPH::BodyID, JPH::Vec3>> incoming_bounces_;
    std::unordered_map<uint64_t, khaoz_token> logical_ids_;
    std::vector<PartitionedBody> partitioned_bodies_;
    uint32_t identity_;
    uint64_t generation_ = 0;
    uint32_t additions_since_broad_phase_maintenance_ = 0;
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

    std::vector<SolveContact> solve_rows_;
    std::vector<SolveIsland> solve_islands_;
    Tick completed_;
    Tick pending_;
    uint64_t writer_ = 0;
};

} // namespace khaoz::physics
