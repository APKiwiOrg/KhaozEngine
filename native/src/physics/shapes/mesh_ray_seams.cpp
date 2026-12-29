#include "physics/shapes/mesh_ray_seams.hpp"

#include "physics/world/world.hpp"

#include <Jolt/Core/HashCombine.h>
#include <Jolt/Physics/Body/Body.h>

#include <algorithm>
#include <bit>
#include <cmath>
#include <limits>

namespace khaoz::physics {
namespace {

// Numbers the authored positions in the order of their first use. Points with equal coordinates share a number.
class PositionIds {
  public:
    PositionIds(std::span<const khaoz_vec3> points, size_t corners)
        : points_(points), ids_(points.size(), unused),
          slots_(std::bit_ceil(2 * std::min(points.size(), corners)), unused) {}

    uint32_t operator[](uint32_t point) {
        auto& id = ids_[point];
        if (id != unused)
            return id;
        const auto position = key(points_[point]);
        const size_t mask = slots_.size() - 1;
        for (auto slot = size_t(JPH::HashBytes(position.data(), sizeof(position))) & mask;; slot = (slot + 1) & mask) {
            const auto first = slots_[slot];
            if (first == unused) {
                slots_[slot] = point;
                id = count_++;
                return id;
            }
            if (key(points_[first]) == position) {
                id = ids_[first];
                return id;
            }
        }
    }

    uint32_t count() const { return count_; }

  private:
    static constexpr uint32_t unused = std::numeric_limits<uint32_t>::max();

    static std::array<uint32_t, 3> key(khaoz_vec3 point) {
        const auto bits = [](float value) { return value == 0 ? 0u : std::bit_cast<uint32_t>(value); };
        return {bits(point.x), bits(point.y), bits(point.z)};
    }

    std::span<const khaoz_vec3> points_;
    std::vector<uint32_t> ids_;
    std::vector<uint32_t> slots_;
    uint32_t count_ = 0;
};

size_t triangle_ordinal(std::span<const khaoz_geometry_triangle> triangles, uint32_t feature) {
    if (feature < triangles.size() && triangles[feature].feature_id == feature)
        return feature;
    const auto found = std::lower_bound(triangles.begin(), triangles.end(), feature,
                                        [](const auto& row, uint32_t id) { return row.feature_id < id; });
    return found != triangles.end() && found->feature_id == feature ? size_t(found - triangles.begin())
                                                                    : triangles.size();
}

float mesh_drift(const BodyEntry& entry, const JPH::Body& body, khaoz_vec3 origin) {
    if (!body.IsStatic() || !entry.installation)
        return 0;
    const auto center = body.GetCenterOfMassPosition();
    const auto& installation = *entry.installation;
    if (center == to_vec(installation.center) && to_vec(origin) == to_vec(installation.origin))
        return installation.errors.front();
    return static_authored_drift(entry.place(body, 0), 0, center, origin);
}

double distance_to_segment_squared(JPH::DVec3Arg a, JPH::DVec3Arg b) {
    const auto delta = b - a;
    const double length = delta.LengthSq();
    const double fraction = length > 0 ? std::clamp(-a.Dot(delta) / length, 0.0, 1.0) : 0;
    return (a + delta * fraction).LengthSq();
}

JPH::DVec3 mesh_front(const khaoz_geometry_triangle& triangle) {
    const JPH::DVec3 a(to_vec(triangle.a)), b(to_vec(triangle.b)), c(to_vec(triangle.c));
    return (c - a).Cross(b - a);
}

} // namespace

void MeshRaySeams::prepare(std::span<const khaoz_geometry_triangle> triangles, std::span<const khaoz_vec3> points,
                           std::span<const uint32_t> indices) {
    corners_.assign(triangles.size(), {});
    PositionIds ids(points, corners_.size() * 3);
    for (size_t i = 0; i < triangles.size(); ++i) {
        const auto authored = indices.subspan(size_t(triangles[i].feature_id) * 3, 3);
        std::ranges::transform(authored, corners_[i].vertices.begin(), [&ids](uint32_t point) { return ids[point]; });
    }

    offsets_.assign(size_t(ids.count()) + 1, 0);
    for (const auto& face : corners_)
        for (const uint32_t vertex : face.vertices)
            ++offsets_[size_t(vertex) + 1];
    for (size_t vertex = 1; vertex < offsets_.size(); ++vertex)
        offsets_[vertex] += offsets_[vertex - 1];
    incidence_.resize(offsets_.back());
    auto write = offsets_;
    for (size_t i = 0; i < corners_.size(); ++i)
        for (const uint32_t vertex : corners_[i].vertices)
            incidence_[write[vertex]++] = uint32_t(i);
    mark_shared_edges();
}

void MeshRaySeams::mark_shared_edges() {
    std::vector<uint32_t> uses(offsets_.size() - 1);
    for (uint32_t vertex = 0; vertex < uses.size(); ++vertex) {
        for (const auto face : incident(vertex))
            for (const auto neighbour : corners_[face].vertices)
                ++uses[neighbour];
        for (const auto i : incident(vertex)) {
            auto& face = corners_[i];
            for (size_t edge = 0; edge < face.vertices.size(); ++edge)
                if (face.vertices[edge] == vertex && uses[face.vertices[(edge + 1) % face.vertices.size()]] > 1)
                    face.shared_edges |= 1u << edge;
        }
        for (const auto face : incident(vertex))
            for (const auto neighbour : corners_[face].vertices)
                uses[neighbour] = 0;
    }
}

std::span<const uint32_t> MeshRaySeams::incident(uint32_t vertex) const {
    const size_t first = offsets_[vertex], last = offsets_[size_t(vertex) + 1];
    return std::span(incidence_).subspan(first, last - first);
}

void MeshRaySeams::refine(const BodyEntry& entry, const JPH::Body& body, const khaoz_query& ray, khaoz_vec3 origin,
                          khaoz_query_result& hit) const {
    const auto& geometry = *entry.shape.geometry;
    const auto& triangles = geometry.triangles;
    const size_t selected = triangle_ordinal(triangles, hit.feature_id);
    if (selected >= corners_.size() || corners_[selected].shared_edges == 0)
        return;
    const double drift = mesh_drift(entry, body, origin);
    if (!std::isfinite(drift))
        return;

    const auto& face = corners_[selected];
    const auto& triangle = triangles[selected];
    const auto rotation = body.GetRotation() * geometry.leaves.front().rotation;
    const bool translation_only = rotation == JPH::Quat::sIdentity();
    const JPH::DMat44 frame(JPH::Mat44::sRotation(rotation));
    const auto rotate = [&](JPH::DVec3Arg vector) { return translation_only ? vector : frame.Multiply3x3(vector); };
    const JPH::DVec3 direction(to_vec(ray.direction));
    const auto shift = JPH::DVec3(body.GetCenterOfMassPosition()) - JPH::DVec3(to_vec(ray.pose.position));
    const auto project = [&](khaoz_vec3 vertex) {
        return (shift + rotate(JPH::DVec3(to_vec(vertex)))).Cross(direction);
    };
    // Test across the ray. An oblique face can move the intersection farther along the ray than the seam moved.
    const std::array projected{project(triangle.a), project(triangle.b), project(triangle.c)};
    const double bound = drift * drift * direction.LengthSq();
    unsigned near_edges = 0;
    for (size_t edge = 0; edge < projected.size(); ++edge)
        if ((face.shared_edges & (1u << edge)) != 0 &&
            distance_to_segment_squared(projected[edge], projected[(edge + 1) % projected.size()]) <= bound)
            near_edges |= 1u << edge;
    if (near_edges == 0)
        return;

    size_t best = selected;
    auto best_front = rotate(mesh_front(triangle)).Normalized();
    double opposition = -best_front.Dot(direction);
    const auto consider = [&](size_t candidate) {
        if (candidate == best)
            return;
        const auto front = rotate(mesh_front(triangles[candidate])).Normalized();
        const double score = -front.Dot(direction);
        if (score > 0 && (score > opposition || (score == opposition && best != selected && candidate < best))) {
            best = candidate;
            best_front = front;
            opposition = score;
        }
    };
    for (size_t corner = 0; corner < face.vertices.size(); ++corner) {
        const auto vertex = face.vertices[corner];
        if (projected[corner].LengthSq() <= bound) {
            for (const auto candidate : incident(vertex))
                consider(candidate);
        } else if ((near_edges & (1u << corner)) != 0) {
            const auto other = face.vertices[(corner + 1) % face.vertices.size()];
            for (const auto candidate : incident(vertex)) {
                const auto& vertices = corners_[candidate].vertices;
                if (std::ranges::find(vertices, other) != vertices.end())
                    consider(candidate);
            }
        }
    }
    if (best != selected) {
        hit.feature_id = triangles[best].feature_id;
        hit.normal = from_vec(JPH::Vec3(best_front));
    }
}

} // namespace khaoz::physics
