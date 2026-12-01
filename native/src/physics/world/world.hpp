#pragma once

#include "handle_table.hpp"
#include <Jolt/Jolt.h>

#include <Jolt/Core/TempAllocator.h>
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
};

enum class RecordKind : uint8_t {
    unsupported = 0,
    body = KHAOZ_RECORD_BODY,
    contact = KHAOZ_RECORD_CONTACT,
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

    static khaoz_status create(const khaoz_world_desc& desc, khaoz_token& token);
    static khaoz_status destroy(khaoz_token token);
    static khaoz_status acquire(khaoz_token token, std::shared_ptr<World>& world);
    std::shared_mutex mutex;
    bool destroyed = false;

  private:
    static khaoz_status construct(const khaoz_world_desc& desc, std::shared_ptr<World>& world);
    static void register_world(std::shared_ptr<World> world, khaoz_token& token);
    khaoz_status update(float dt, uint32_t collision_steps);
    bool capture_bodies();

    struct Tick {
        uint64_t id = 0;
        std::vector<khaoz_body_record> bodies;
        std::vector<khaoz_contact_record> contacts;
    };

    WorldRuntime& runtime_;
    WorldLayers layers_;
    StepScratch scratch_;
    ContactCollector contacts_;
    JPH::PhysicsSystem physics_;
    HandleTable<BodyEntry, HandleKind::body> bodies_;
    std::unordered_map<uint64_t, khaoz_token> logical_ids_;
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
