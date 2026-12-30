#pragma once

#include "khaoz/khaoz_shapes.h"

#include <array>
#include <cstddef>
#include <span>
#include <vector>

namespace JPH {
class Body;
}

namespace khaoz::physics {

struct BodyEntry;

class MeshRaySeams {
  public:
    void prepare(std::span<const khaoz_geometry_triangle> triangles, std::span<const khaoz_vec3> points,
                 std::span<const uint32_t> indices);
    void refine(const BodyEntry& entry, const JPH::Body& body, const khaoz_query& ray, khaoz_vec3 origin,
                khaoz_query_result& hit) const;

  private:
    struct Corners {
        std::array<uint32_t, 3> vertices{};
        unsigned shared_edges = 0;
    };

    void mark_shared_edges();
    std::span<const uint32_t> incident(uint32_t vertex) const;

    std::vector<Corners> corners_;
    std::vector<size_t> offsets_;
    std::vector<uint32_t> incidence_;
};

} // namespace khaoz::physics
