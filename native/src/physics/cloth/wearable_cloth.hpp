#pragma once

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

struct WearableCloth {
    JPH::BodyID body;
    JPH::SoftBodyMotionProperties* motion = nullptr;
    JPH::RefConst<JPH::SoftBodySharedSettings> shared;
    uint32_t iterations = 0;
    float half_thickness = 0;
    float damping = 0;
    float static_friction = 0;
    float kinetic_friction = 0;
    uint64_t epoch = 0;
    uint64_t generation = 0;
    uint64_t staged = 0;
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

    UnassignedBody create_body(JPH::BodyInterface& interface, std::span<const khaoz_vec3> fitted);
    void skin(JPH::Body& rigid, std::span<const khaoz_vec3> targets, JPH::TempAllocator& scratch);
    bool capture(JPH::Body& rigid);
};

class CosmeticContacts final : public JPH::SoftBodyContactListener {
  public:
    CosmeticContacts(const std::vector<std::shared_ptr<WearableCloth>>& cloth, const JPH::PhysicsSystem& physics)
        : cloth_(cloth), physics_(physics) {}

  private:
    JPH::SoftBodyValidateResult OnSoftBodyContactValidate(const JPH::Body&, const JPH::Body& other,
                                                          JPH::SoftBodyContactSettings& settings) override;
    void OnSoftBodyContactAdded(const JPH::Body& body, const JPH::SoftBodyManifold& manifold) override;

    const std::vector<std::shared_ptr<WearableCloth>>& cloth_;
    const JPH::PhysicsSystem& physics_;
};

} // namespace khaoz::physics
