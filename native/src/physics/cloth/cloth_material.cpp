#include "wearable_cloth.hpp"

#include "physics/world/fp_scope.hpp"

#include <Jolt/Physics/Body/Body.h>

#include <cmath>

namespace khaoz::physics {

void WearableCloth::setup_material() {
    const FpScope fp;
    air_area_inverse.resize(nodes.size());
    rest_areas.reserve(shared->mFaces.size());
    for (const auto& face : shared->mFaces) {
        const auto a = to_vec(nodes[face.mVertex[0]].rest);
        const auto b = to_vec(nodes[face.mVertex[1]].rest);
        const auto c = to_vec(nodes[face.mVertex[2]].rest);
        const float area = .5f * (b - a).Cross(c - a).Length();
        rest_areas.push_back(area);
        for (const auto index : face.mVertex)
            air_area_inverse[index] += area;
    }
    for (auto& area : air_area_inverse)
        area = area > 0 ? 1.0f / area : 0.0f;
    drag.resize(nodes.size());
}

void WearableCloth::refresh_next_bounds(const JPH::Body& soft_body, JPH::Vec3Arg gravity) const {
    const auto local = soft_body.GetCenterOfMassTransform().Multiply3x3Transposed(gravity);
    const float factor = air_decay > 0 || metric ? 1.0f : .5f * (1 + 1.0f / float(iterations));
    motion->RefreshKhaozContactBounds(cloth_tick_seconds, factor * JPH::Square(cloth_tick_seconds) * local);
}

void WearableCloth::predict_velocity(const JPH::Body& soft_body, JPH::Vec3Arg gravity) {
    const FpScope fp;
    const auto& particles = motion->GetVertices();
    for (size_t i = 0; i < nodes.size(); ++i)
        prior_velocity[i] = particles[i].mVelocity;
    if (air_decay == 0 && !metric)
        return;
    const float loss = -std::expm1(-air_decay * cloth_tick_seconds);
    const auto gravity_step = soft_body.GetCenterOfMassTransform().Multiply3x3Transposed(gravity) * cloth_tick_seconds;
    std::fill(drag.begin(), drag.end(), JPH::Vec3::sZero());
    for (size_t i = 0; i < shared->mFaces.size(); ++i) {
        const auto& face = shared->mFaces[i];
        const auto a = particles[face.mVertex[0]].mPosition;
        const auto b = particles[face.mVertex[1]].mPosition;
        const auto c = particles[face.mVertex[2]].mPosition;
        const auto normal = (b - a).Cross(c - a).NormalizedOr(JPH::Vec3::sZero());
        for (const auto index : face.mVertex) {
            const auto velocity = particles[index].mVelocity + gravity_step;
            drag[index] += (rest_areas[i] * velocity.Dot(normal)) * normal;
        }
    }
    for (size_t i = 0; i < nodes.size(); ++i)
        if (particles[i].mInvMass > 0)
            prior_velocity[i] += gravity_step - (loss * air_area_inverse[i]) * drag[i];
}

} // namespace khaoz::physics
