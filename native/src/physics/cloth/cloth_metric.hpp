#pragma once

#include "khaoz/khaoz_cloth.h"

#include <Jolt/Jolt.h>
#include <Jolt/Math/Vec3.h>
#include <Jolt/Physics/Body/BodyID.h>
#include <Jolt/Physics/SoftBody/SoftBodyVertex.h>

#include <array>
#include <span>
#include <vector>

namespace khaoz::physics {

class ClothMetric {
  public:
    bool initialize(const khaoz_cloth_bind_desc& desc);
    bool predict(std::span<const JPH::SoftBodyVertex> vertices, std::span<JPH::Vec3> velocity,
                 std::span<const khaoz_vec3> closing, JPH::Mat44Arg inverse, float seconds, float damping);

  private:
    using NodeSet = std::array<uint32_t, 4>;
    using Gradient = std::array<JPH::Vec3, 4>;
    struct Membrane {
        NodeSet nodes;
        std::array<float, 4> basis;
        JPH::Vec3 rest, compliance;
    };
    struct Row {
        NodeSet nodes;
        Gradient gradients;
        float lambda, inverse_alpha, rhs;
    };
    std::vector<Membrane> faces_;
    std::vector<khaoz_cloth_bend> hinges_;
    std::vector<Row> rows_;
    std::vector<JPH::Vec3> opening_, predicted_, delta_;
    std::vector<int> dof_, first_, offset_;
    std::vector<bool> pinned_;
    std::vector<double> mass_, matrix_, rhs_;

    void include(const NodeSet& nodes);
    void assemble(Row& row, const NodeSet& nodes, const Gradient& gradients, float alpha, float error, float damping);
    bool project(float seconds, float damping);
    bool solve();
};

} // namespace khaoz::physics
