#pragma once

#include "cloth_metric.hpp"
#include "khaoz/khaoz_cloth.h"
#include "physics/world/world.hpp"

#include <Jolt/Physics/SoftBody/SoftBodyContactListener.h>
#include <Jolt/Physics/SoftBody/SoftBodyMotionProperties.h>

namespace khaoz::physics {

inline constexpr float cloth_tick_seconds = 1.0f / 120.0f;
inline constexpr uint32_t cloth_max_supports = 64;

struct SupportMotion {
    JPH::BodyID id;
    khaoz_token token;
    JPH::Mat44 closing_to_opening;
};

struct ParticleWitness {
    JPH::BodyID collider;
    JPH::Vec3 point;
};

struct WearableCloth {
    JPH::BodyID body;
    JPH::SoftBodyMotionProperties* motion = nullptr;
    JPH::RefConst<JPH::SoftBodySharedSettings> shared;
    std::unique_ptr<ClothMetric> metric;
    uint32_t iterations = 0;
    float half_thickness = 0;
    float damping = 0;
    float air_decay = 0;
    float static_friction = 0;
    float kinetic_friction = 0;
    uint64_t epoch = 0;
    uint64_t generation = 0;
    uint64_t staged = 0;
    uint64_t advanced = 0;
    bool metric_refused = false;
    bool resume_skin = false;
    bool corrected = false;
    bool reject_readback = false;
    std::vector<khaoz_vec3> solver_opening;
    std::vector<float> rest_areas;
    std::vector<float> air_area_inverse;
    JPH::Array<JPH::Vec3> drag;
    std::vector<khaoz_cloth_node> nodes;
    std::vector<khaoz_cloth_vertex> accepted;
    std::vector<khaoz_cloth_vertex> candidate;
    std::vector<khaoz_vec3> opening;
    std::vector<khaoz_vec3> closing;
    std::vector<khaoz_cloth_support> supports;
    JPH::Array<JPH::Mat44> joints;
    JPH::Array<JPH::Vec3> prior_velocity;
    std::vector<SupportMotion> support_motion;
    std::vector<khaoz_cloth_contact> contacts;
    std::vector<ParticleWitness> particle_witnesses;

    UnassignedBody create_body(JPH::BodyInterface& interface, std::span<const khaoz_vec3> fitted);
    void skin(JPH::Body& rigid, std::span<const khaoz_vec3> targets, JPH::TempAllocator& scratch);
    bool capture(JPH::Body& rigid);
    void refresh_next_bounds(const JPH::Body& body, JPH::Vec3Arg gravity) const;
    void predict_velocity(const JPH::Body& rigid, JPH::Vec3Arg gravity);
    bool within_skin(size_t index, JPH::Vec3Arg local) const;
    JPH::Vec3 bound_to_skin(size_t index, JPH::Vec3Arg local) const;
    void setup_material();
};

class CosmeticContacts final : public JPH::SoftBodyContactListener {
  public:
    void begin_tick() { moving_colliders_.clear(); }
    void capture_opening(const JPH::Body& body, khaoz_token token);
    void finish_motion(const JPH::BodyInterface& bodies);
    bool apply_friction(WearableCloth& cloth, JPH::Body& body) const;
    explicit CosmeticContacts(const std::vector<std::shared_ptr<WearableCloth>>& cloth) : cloth_(cloth) {}

  private:
    JPH::SoftBodyValidateResult OnSoftBodyContactValidate(const JPH::Body&, const JPH::Body& other,
                                                          JPH::SoftBodyContactSettings& settings) override;
    void OnSoftBodyContactAdded(const JPH::Body& body, const JPH::SoftBodyManifold& manifold) override;

    const std::vector<std::shared_ptr<WearableCloth>>& cloth_;
    std::vector<SupportMotion> rigid_motion_;
    std::vector<JPH::BodyID> moving_colliders_;
};

} // namespace khaoz::physics
