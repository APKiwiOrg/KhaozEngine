#pragma once

#include "khaoz/khaoz_dynamics.h"
#include "physics/shapes/absolute_coordinate.hpp"
#include "physics/shapes/box_face_bounds.hpp"
#include "physics/shapes/mesh_ray_seams.hpp"

#include <Jolt/Jolt.h>
#include <Jolt/Physics/Collision/Shape/Shape.h>

#include <array>
#include <cstring>
#include <exception>
#include <map>
#include <memory>
#include <span>
#include <vector>

namespace JPH {
class BodyInterface;
class ConvexHullShape;
class MeshShape;
} // namespace JPH

namespace khaoz::physics {

struct RepresentedLeaf {
    JPH::RefConst<JPH::Shape> solver;
    JPH::Vec3 position_com;
    JPH::Quat rotation;
};

struct PartitionedBody {
    uint64_t logical_id;
    khaoz_pose install_pose;
    JPH::Vec3 install_center;
    JPH::Quat install_rotation;
};

struct PartitionedHull {
    khaoz_pose leaf_pose{};
    std::vector<JPH::Vec3> authored_points;
    std::vector<std::vector<uint32_t>> polygons;
    std::vector<JPH::Vec3> points;
    uint32_t first_face = 0;
    uint32_t face_count = 0;
    uint32_t vertex_entries = 0;
};

struct AuthoredShape {
    std::vector<khaoz_shape_leaf_desc> leaves;
    std::vector<khaoz_vec3> vertices;
    std::vector<uint32_t> indices;

    khaoz_shape_desc description() const noexcept {
        return {leaves.data(),           vertices.data(),           indices.data(),
                uint32_t(leaves.size()), uint32_t(vertices.size()), uint32_t(indices.size())};
    }
};

struct RepresentedGeometry {
    BoxFaceBounds box_faces;
    MeshRaySeams mesh_ray_seams;
    AuthoredShape source;

    std::vector<RepresentedLeaf> leaves;
    std::vector<khaoz_geometry_leaf> records;
    std::map<uint32_t, PartitionedHull> partitions;
    std::vector<khaoz_geometry_face> faces;
    std::vector<khaoz_geometry_vertex> vertices;
    std::vector<khaoz_geometry_triangle> triangles;
    std::vector<khaoz_geometry_manifest> manifest;
};

enum class GeometryRecordKind : uint8_t {
    unsupported = 0,
    leaf = KHAOZ_GEOMETRY_LEAF,
    face = KHAOZ_GEOMETRY_FACE,
    vertex = KHAOZ_GEOMETRY_VERTEX,
    triangle = KHAOZ_GEOMETRY_TRIANGLE,
    manifest = KHAOZ_GEOMETRY_MANIFEST
};

struct PreparedShape {
    JPH::RefConst<JPH::Shape> solver;
    std::shared_ptr<const RepresentedGeometry> geometry;
};

struct InstallPlacement {
    khaoz_pose pose;
    khaoz_vec3 origin;
    khaoz_vec3 center;
    std::vector<float> errors;
    std::array<AbsoluteCoordinate, 3> authored_absolute_position;
};

struct PlacedGeometry {
    std::shared_ptr<const RepresentedGeometry> geometry;
    JPH::RVec3 center;
    JPH::Quat rotation;
    uint64_t logical_id;
    khaoz_token shape;
    uint32_t mobility;
    uint32_t layer_mask;
    JPH::Vec3 shape_center_of_mass;
    std::shared_ptr<const InstallPlacement> installation{};
    khaoz_vec3 tick_solver_center{};
};

using BodyInstall = khaoz_body_install;

struct BodyInstallRefusal final : std::exception {
    struct Detail {
        khaoz_status status;
        uint32_t reason = static_cast<uint32_t>(KHAOZ_SHAPE_REFUSAL_NONE);
    };

    explicit BodyInstallRefusal(khaoz_status status) noexcept : BodyInstallRefusal(Detail{.status = status}) {}
    explicit BodyInstallRefusal(Detail detail) noexcept : status(detail.status), reason(detail.reason) {}

    khaoz_status status;
    uint32_t reason;
};

struct UnassignedBodyDeleter {
    JPH::BodyInterface* bodies;
    void operator()(JPH::Body* body) const noexcept;
};

using UnassignedBody = std::unique_ptr<JPH::Body, UnassignedBodyDeleter>;

JPH::Quat to_quat(khaoz_quat value) noexcept;
khaoz_quat from_quat(JPH::QuatArg value) noexcept;
bool valid_pose(const khaoz_pose& pose) noexcept;
bool valid_box(khaoz_vec3 size) noexcept;
bool valid_body_install(const BodyInstall& install) noexcept;
uint32_t mobility(const JPH::Body& body) noexcept;
khaoz_token shape_token(khaoz_token body) noexcept;
PreparedShape prepare_box(khaoz_vec3 half_extents);
khaoz_status prepare_shape(const khaoz_shape_desc& desc, PreparedShape& output,
                           khaoz_shape_refusal_reason* detail = nullptr);
enum class BodyPoseSource : uint8_t { authored, checkpoint };

UnassignedBody stage_body(JPH::BodyInterface& bodies, const PreparedShape& shape, const BodyInstall& install,
                          const khaoz_rigid_motion* motion = nullptr, BodyPoseSource source = BodyPoseSource::authored);
bool capture_leaf_bounds(std::vector<khaoz_leaf_evidence>* records, const PlacedGeometry& placed, uint64_t generation,
                         khaoz_vec3 origin = {});
float static_authored_drift(const PlacedGeometry& placed, uint32_t leaf, JPH::Vec3Arg center, khaoz_vec3 origin);
khaoz_status copy_leaf_bounds(std::span<const khaoz_leaf_evidence> records, void* dst, uint32_t cap,
                              khaoz_counts& counts);

struct PartitionedHullCook {
    JPH::RefConst<JPH::Shape> shape;
    float error = 0;
    std::vector<khaoz_vec3> stock_points;
    khaoz_shape_refusal_reason refusal = KHAOZ_SHAPE_REFUSAL_HULL_PARTITION_UNAVAILABLE;
};

PartitionedHullCook cook_partitioned_hull(std::span<const khaoz_vec3> points, RepresentedGeometry& geometry);
bool audit_leaf_pose(const JPH::Shape& shape, const khaoz_pose& requested, const khaoz_pose& represented, float& error);
InstallPlacement certify_install_placement(const PreparedShape& shape, const BodyInstall& install,
                                           const JPH::Body& body, khaoz_vec3 origin);
bool audit_hull(const JPH::ConvexHullShape& hull, std::span<const khaoz_vec3> points, RepresentedGeometry& geometry,
                float& error);
bool audit_mesh(const JPH::MeshShape& mesh, std::span<const khaoz_vec3> points, std::span<const uint32_t> indices,
                std::vector<bool> expected, size_t count, RepresentedGeometry& geometry, float& error,
                khaoz_shape_refusal_reason& refusal);

template <class Record>
khaoz_status copy_records(std::span<const Record> records, void* dst, uint32_t cap, khaoz_counts& counts) {
    counts.required = uint32_t(records.size());
    if (cap < counts.required)
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    if (!records.empty()) {
        if (!dst)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        std::memcpy(dst, records.data(), records.size_bytes());
    }
    counts.written = counts.required;
    return KHAOZ_OK;
}

} // namespace khaoz::physics
