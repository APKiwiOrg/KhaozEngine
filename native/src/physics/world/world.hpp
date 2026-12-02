#pragma once

#include "handle_table.hpp"
#include "physics/dynamics/constraint_entry.hpp"
#include "physics/shapes/shape_store.hpp"
#include "step_scratch.hpp"

#include <Jolt/Physics/Collision/ContactListener.h>
#include <Jolt/Physics/PhysicsSystem.h>

#include <atomic>
#include <memory>
#include <mutex>
#include <shared_mutex>
#include <unordered_map>
#include <vector>

namespace khaoz::physics {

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

class ContactCollector final : public JPH::ContactListener {
  public:
    void begin(size_t limit);
    bool copy_to(std::vector<khaoz_contact_record>& records) const;

  private:
    void OnContactAdded(const JPH::Body& a, const JPH::Body& b, const JPH::ContactManifold& manifold,
                        JPH::ContactSettings& settings) override;
    void OnContactPersisted(const JPH::Body& a, const JPH::Body& b, const JPH::ContactManifold& manifold,
                            JPH::ContactSettings& settings) override;
    void record(const JPH::Body& a, const JPH::Body& b, const JPH::ContactManifold& manifold) noexcept;
    std::unique_ptr<khaoz_contact_record[]> storage_;
    size_t capacity_ = 0;
    size_t limit_ = 0;
    std::atomic<uint64_t> next_ = 0;
};

struct BodyEntry {
    JPH::BodyID id;
    uint64_t logical_id = 0;
    PreparedShape shape;
    uint32_t layer_mask = 0;
    float sleep_threshold = -1;

    PlacedGeometry place(const JPH::Body& body, khaoz_token token) const;
};

bool capture_body_record(const JPH::Body& body, khaoz_body_record& record);

enum class RecordKind : uint8_t {
    unsupported = 0,
    body = KHAOZ_RECORD_BODY,
    contact = KHAOZ_RECORD_CONTACT,
    leaf_bounds = KHAOZ_RECORD_LEAF_BOUNDS,
    live_leaf_bounds = KHAOZ_RECORD_LIVE_LEAF_BOUNDS,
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

    static khaoz_status create(const khaoz_world_desc& desc, khaoz_token& token);
    static khaoz_status destroy(khaoz_token token);
    static khaoz_status acquire(khaoz_token token, std::shared_ptr<World>& world);
    std::shared_mutex mutex;
    bool destroyed = false;

  private:
    static khaoz_status construct(const khaoz_world_desc& desc, std::shared_ptr<World>& world);
    static void register_world(std::shared_ptr<World> world, khaoz_token& token);
    khaoz_status update(float dt, uint32_t collision_steps);
    khaoz_status apply_single_velocity(const khaoz_batch_view& batch, khaoz_operation_error& error);
    khaoz_status apply_single_target(const khaoz_batch_view& batch, khaoz_operation_error& error);
    void prepare_rigid_response();
    void finish_rigid_response();
    void update_drives(float dt);
    void remove_constraint(const ConstraintEntry& entry);
    void remove_body_constraints(khaoz_token body);
    bool capture_bodies();
    bool capture_leaves(std::vector<khaoz_leaf_bounds>& records, uint64_t generation,
                        std::vector<PlacedGeometry>* placements = nullptr) const;
    khaoz_status stage_rebased_bodies(JPH::Vec3Arg delta, JPH::BodyIDVector* ids,
                                      std::vector<khaoz_leaf_bounds>* leaves) const;
    const BodyEntry* find_body(uint64_t logical_id) const noexcept;
    khaoz_token install_body(const PreparedShape& shape, const BodyInstall& install, const khaoz_rigid_motion* motion);

    struct Tick {
        uint64_t id = 0;
        std::vector<khaoz_body_record> bodies;
        std::vector<khaoz_contact_record> contacts;
        std::vector<khaoz_leaf_bounds> leaves;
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
    std::vector<std::pair<JPH::BodyID, JPH::Vec3>> incoming_bounces_;
    std::unordered_map<uint64_t, khaoz_token> logical_ids_;
    std::vector<PartitionedBody> partitioned_bodies_;
    uint32_t identity_;
    uint64_t generation_ = 0;
    JPH::BodyIDVector body_ids_;
    uint32_t body_capacity_;
    uint32_t contact_capacity_;
    uint32_t worker_mode_;
    bool faulted_ = false;
    Tick completed_;
    Tick pending_;
    uint64_t writer_ = 0;
};

} // namespace khaoz::physics
