#include "physics/shapes/authored_hull.hpp"
#include "physics/world/world.hpp"

#include "physics/dynamics/rigid_speed.hpp"
#include "physics/shapes/hull_contact_frame.hpp"
#include "physics/world/fp_scope.hpp"

#include <Jolt/Core/ByteBuffer.h>

#include <Jolt/AABBTree/TriangleCodec/TriangleCodecIndexed8BitPackSOA4Flags.h>
#include <Jolt/Physics/Body/BodyCreationSettings.h>
#include <Jolt/Physics/Collision/Shape/BoxShape.h>
#include <Jolt/Physics/Collision/Shape/CapsuleShape.h>
#include <Jolt/Physics/Collision/Shape/ConvexHullShape.h>
#include <Jolt/Physics/Collision/Shape/CylinderShape.h>
#include <Jolt/Physics/Collision/Shape/MeshShape.h>
#include <Jolt/Physics/Collision/Shape/RotatedTranslatedShape.h>
#include <Jolt/Physics/Collision/Shape/SphereShape.h>
#include <Jolt/Physics/Collision/Shape/StaticCompoundShape.h>

#include <array>
#include <bit>
#include <cmath>
#include <limits>
#include <unordered_set>

namespace khaoz::physics {
namespace {

constexpr khaoz_pose identity_pose{{0, 0, 0}, {0, 0, 0, 1}};

bool valid_range(uint32_t total, uint32_t first, uint32_t count) { return first <= total && count <= total - first; }

bool valid_bounds(const JPH::AABox& bounds) {
    return bounds.IsValid() && finite(from_vec(bounds.mMin)) && finite(from_vec(bounds.mMax));
}

using MeshTriangleKey = std::array<std::array<uint32_t, 3>, 3>;

struct MeshTriangleHash {
    size_t operator()(const MeshTriangleKey& key) const { return size_t(JPH::HashBytes(key.data(), sizeof(key))); }
};

MeshTriangleKey mesh_triangle_key(khaoz_vec3 a, khaoz_vec3 b, khaoz_vec3 c) {
    const auto bits = [](float value) { return value == 0 ? 0u : std::bit_cast<uint32_t>(value); };
    const auto point = [bits](khaoz_vec3 p) { return std::array{bits(p.x), bits(p.y), bits(p.z)}; };
    MeshTriangleKey key{point(a), point(b), point(c)};
    std::rotate(key.begin(), std::min_element(key.begin(), key.end()), key.end());
    return key;
}

bool mesh_triangle_has_area(khaoz_vec3 a, khaoz_vec3 b, khaoz_vec3 c) {
    const std::array ab{double(b.x) - a.x, double(b.y) - a.y, double(b.z) - a.z};
    const std::array ac{double(c.x) - a.x, double(c.y) - a.y, double(c.z) - a.z};
    for (size_t axis = 0; axis < 3; ++axis) {
        const auto i = (axis + 1) % 3;
        const auto j = (axis + 2) % 3;
        const double left = ab[i] * ac[j], right = ab[j] * ac[i];
        if (std::abs(left - right) > (4 * std::numeric_limits<double>::epsilon()) * (std::abs(left) + std::abs(right)))
            return true;
    }
    const auto origin = exact(to_vec(a));
    const auto normal = cross(exact(to_vec(b)) - origin, exact(to_vec(c)) - origin);
    return normal.x.sign() != 0 || normal.y.sign() != 0 || normal.z.sign() != 0;
}

JPH::RefConst<JPH::Shape> cook_mesh(std::span<const khaoz_vec3> points, std::span<const uint32_t> indices,
                                    RepresentedGeometry& geometry, float& max_error,
                                    khaoz_shape_refusal_reason& refusal) {
    if (indices.empty() || indices.size() % 3 != 0 ||
        !std::all_of(indices.begin(), indices.end(), [points](uint32_t index) { return index < points.size(); })) {
        refusal = KHAOZ_SHAPE_REFUSAL_INVALID_MESH_INPUT;
        return {};
    }

    JPH::MeshShapeSettings settings;
    settings.mPerTriangleUserData = true;
    settings.mTriangleVertices.reserve(points.size());
    for (const auto point : points)
        settings.mTriangleVertices.emplace_back(point.x, point.y, point.z);
    const size_t count = indices.size() / 3;
    settings.mIndexedTriangles.reserve(count);
    std::unordered_set<MeshTriangleKey, MeshTriangleHash> unique;
    unique.reserve(count);
    std::vector<bool> expected(count);
    for (size_t id = 0; id < count; ++id) {
        const auto ia = indices[3 * id], ib = indices[3 * id + 1], ic = indices[3 * id + 2];
        const auto a = points[ia], b = points[ib], c = points[ic];
        if (!mesh_triangle_has_area(a, b, c) || !unique.insert(mesh_triangle_key(a, b, c)).second)
            continue;
        settings.mIndexedTriangles.emplace_back(ia, ic, ib, 0, uint32_t(id));
        expected[id] = true;
    }
    if (settings.mIndexedTriangles.empty()) {
        refusal = KHAOZ_SHAPE_REFUSAL_COOKING_TRIANGLE_LOSS;
        return {};
    }
    const JPH::TriangleCodecIndexed8BitPackSOA4Flags::ValidationContext packed(settings.mIndexedTriangles,
                                                                               settings.mTriangleVertices);
    if (std::any_of(settings.mIndexedTriangles.begin(), settings.mIndexedTriangles.end(),
                    [&settings, &packed](const auto& triangle) {
                        return triangle.IsDegenerate(settings.mTriangleVertices) || packed.IsDegenerate(triangle);
                    })) {
        refusal = KHAOZ_SHAPE_REFUSAL_COOKING_TRIANGLE_LOSS;
        return {};
    }
    const auto result = settings.Create();
    if (!result.IsValid()) {
        refusal = KHAOZ_SHAPE_REFUSAL_UNSUPPORTED_SHAPE;
        return {};
    }
    const auto* mesh = static_cast<const JPH::MeshShape*>(result.Get().GetPtr());
    refusal = KHAOZ_SHAPE_REFUSAL_GEOMETRY_AUDIT_FAILED;
    if (mesh->GetCenterOfMass() != JPH::Vec3::sZero() ||
        !audit_mesh(*mesh, points, indices, std::move(expected), settings.mIndexedTriangles.size(), geometry, max_error,
                    refusal))
        return {};
    refusal = KHAOZ_SHAPE_REFUSAL_NONE;
    return mesh;
}

JPH::RefConst<JPH::Shape> cook_leaf(const khaoz_shape_leaf_desc& desc, std::span<const khaoz_vec3> points,
                                    std::span<const uint32_t> indices, RepresentedGeometry& geometry,
                                    khaoz_geometry_leaf& row, khaoz_shape_refusal_reason& refusal) {
    const auto p = desc.parameters;
    if (!finite(p) || (!points.empty() && desc.kind != KHAOZ_SHAPE_HULL && desc.kind != KHAOZ_SHAPE_MESH) ||
        (!indices.empty() && desc.kind != KHAOZ_SHAPE_MESH))
        return {};

    switch (desc.kind) {
    case KHAOZ_SHAPE_BOX: {
        if (!valid_box(p))
            return {};
        auto shape = JPH::Ref<JPH::BoxShape>(new JPH::BoxShape(to_vec(p), 0));
        row.parameters = from_vec(shape->GetHalfExtent());
        row.convex_radius = shape->GetConvexRadius();
        return shape.GetPtr();
    }
    case KHAOZ_SHAPE_SPHERE:
        if (p.x <= 0)
            return {};
        break;
    case KHAOZ_SHAPE_CAPSULE:
        if (p.x <= 0 || p.y < 0 || (p.y > 0 && p.y * 0.5f == 0))
            return {};
        if (p.y > 0) {
            auto shape = JPH::Ref<JPH::CapsuleShape>(new JPH::CapsuleShape(p.y * 0.5f, p.x));
            row.parameters = {shape->GetRadius(), 2 * shape->GetHalfHeightOfCylinder(), 0};
            row.convex_radius = shape->GetRadius();
            return shape.GetPtr();
        }
        break;
    case KHAOZ_SHAPE_CYLINDER: {
        if (p.x <= 0 || p.y * 0.5f <= 0)
            return {};
        auto shape = JPH::Ref<JPH::CylinderShape>(new JPH::CylinderShape(p.y * 0.5f, p.x, 0));
        row.parameters = {shape->GetRadius(), 2 * shape->GetHalfHeight(), 0};
        row.convex_radius = shape->GetConvexRadius();
        return shape.GetPtr();
    }
    case KHAOZ_SHAPE_HULL: {
        JPH::ConvexHullShapeSettings settings;
        settings.mMaxConvexRadius = 0;
        if (points.size() > JPH::ConvexHullShape::cMaxPointsInHull) {
            const auto partition = cook_partitioned_hull(points, geometry);
            if (partition.shape) {
                row.max_vertex_error = partition.error;
                return partition.shape;
            }
            if (partition.stock_points.empty()) {
                refusal = partition.refusal;
                return {};
            }
            settings.mPoints.reserve(partition.stock_points.size());
            for (const auto point : partition.stock_points)
                settings.mPoints.push_back(to_vec(point));
        } else {
            if (!has_authored_volume(points)) {
                refusal = KHAOZ_SHAPE_REFUSAL_GEOMETRY_AUDIT_FAILED;
                return {};
            }
            settings.mPoints.reserve(points.size());
            for (const auto point : points)
                settings.mPoints.push_back(to_vec(point));
        }
        const auto result = settings.Create();
        if (!result.IsValid()) {
            refusal = KHAOZ_SHAPE_REFUSAL_UNSUPPORTED_SHAPE;
            return {};
        }
        const auto* hull = static_cast<const JPH::ConvexHullShape*>(result.Get().GetPtr());
        row.convex_radius = hull->GetConvexRadius();
        if (row.convex_radius != 0 || !audit_hull(*hull, points, geometry, row.max_vertex_error)) {
            refusal = KHAOZ_SHAPE_REFUSAL_GEOMETRY_AUDIT_FAILED;
            return {};
        }
        return hull;
    }
    case KHAOZ_SHAPE_MESH:
        return cook_mesh(points, indices, geometry, row.max_vertex_error, refusal);
    default:
        refusal = KHAOZ_SHAPE_REFUSAL_UNSUPPORTED_SHAPE;
        return {};
    }

    auto shape = JPH::Ref<JPH::SphereShape>(new JPH::SphereShape(p.x));
    row.kind = KHAOZ_SHAPE_SPHERE;
    row.parameters = {shape->GetRadius(), 0, 0};
    row.convex_radius = shape->GetRadius();
    return shape.GetPtr();
}

JPH::RefConst<JPH::Shape> cook_root(JPH::StaticCompoundShapeSettings& compound, RepresentedGeometry& geometry) {
    if (geometry.leaves.size() == 1) {
        auto& leaf = geometry.leaves.front();
        const auto offset = leaf.position_com;
        leaf.position_com = JPH::Vec3::sZero();
        const auto rotation = leaf.rotation;
        leaf.rotation = JPH::Quat::sIdentity();
        if (offset == JPH::Vec3::sZero() && rotation == JPH::Quat::sIdentity())
            return leaf.solver;
        const auto result = JPH::RotatedTranslatedShapeSettings(offset, rotation, leaf.solver.GetPtr()).Create();
        if (!result.IsValid())
            return {};
        leaf.rotation = static_cast<const JPH::RotatedTranslatedShape*>(result.Get().GetPtr())->GetRotation();
        return result.Get().GetPtr();
    }

    const auto result = compound.Create();
    if (!result.IsValid())
        return {};
    const auto* root = static_cast<const JPH::StaticCompoundShape*>(result.Get().GetPtr());
    if (root->GetNumSubShapes() != geometry.leaves.size())
        return {};
    std::vector<bool> seen(geometry.leaves.size());
    for (uint32_t i = 0; i < root->GetNumSubShapes(); ++i) {
        const auto& child = root->GetSubShape(i);
        const uint32_t id = child.mUserData;
        if (id >= geometry.leaves.size() || seen[id])
            return {};
        auto& leaf = geometry.leaves[id];
        if (leaf.solver.GetPtr() != child.mShape.GetPtr())
            return {};
        leaf.position_com = child.GetPositionCOM();
        leaf.rotation = child.GetRotation();
        seen[id] = true;
    }
    return root;
}

JPH::EMotionType motion_type(uint32_t mobility) {
    switch (mobility) {
    case KHAOZ_MOBILITY_STATIC:
        return JPH::EMotionType::Static;
    case KHAOZ_MOBILITY_KINEMATIC:
        return JPH::EMotionType::Kinematic;
    case KHAOZ_MOBILITY_DYNAMIC:
        return JPH::EMotionType::Dynamic;
    default:
        throw BodyInstallRefusal{KHAOZ_ERROR_INVALID_ARGUMENT};
    }
}

} // namespace

JPH::Quat to_quat(khaoz_quat value) noexcept { return {value.x, value.y, value.z, value.w}; }

khaoz_quat from_quat(JPH::QuatArg value) noexcept { return {value.GetX(), value.GetY(), value.GetZ(), value.GetW()}; }

bool valid_pose(const khaoz_pose& pose) noexcept {
    return finite(pose.position) && to_quat(pose.orientation).IsNormalized();
}

bool valid_box(khaoz_vec3 size) noexcept { return finite(size) && size.x > 0 && size.y > 0 && size.z > 0; }

bool valid_body_install(const BodyInstall& install) noexcept {
    return install.logical_id != 0 && valid_pose(install.pose) && std::isfinite(install.friction) &&
           install.friction >= 0 && std::isfinite(install.restitution) && install.restitution >= 0 &&
           install.restitution <= 1 && std::isfinite(install.mass) &&
           (install.mobility == KHAOZ_MOBILITY_DYNAMIC ? install.mass > 0 : install.mass == 0);
}

uint32_t mobility(const JPH::Body& body) noexcept {
    switch (body.GetMotionType()) {
    case JPH::EMotionType::Static:
        return KHAOZ_MOBILITY_STATIC;
    case JPH::EMotionType::Kinematic:
        return KHAOZ_MOBILITY_KINEMATIC;
    case JPH::EMotionType::Dynamic:
        return KHAOZ_MOBILITY_DYNAMIC;
    }
    return 0;
}

khaoz_token shape_token(khaoz_token body) noexcept {
    return Token::make(Token::identity(body), HandleKind::shape, Token::generation(body), Token::slot(body));
}

PreparedShape prepare_box(khaoz_vec3 half_extents) {
    const khaoz_shape_leaf_desc leaf{KHAOZ_SHAPE_BOX, 0, 0, 0, 0, identity_pose, half_extents};
    const khaoz_shape_desc desc{&leaf, nullptr, nullptr, 1, 0, 0};
    PreparedShape shape;
    khaoz_shape_refusal_reason refusal;
    if (const auto status = prepare_shape(desc, shape, &refusal); status != KHAOZ_OK)
        throw BodyInstallRefusal{
            BodyInstallRefusal::Detail{.status = status, .reason = static_cast<uint32_t>(refusal)}};
    return shape;
}

khaoz_status prepare_shape(const khaoz_shape_desc& desc, PreparedShape& output, khaoz_shape_refusal_reason* detail) {
    khaoz_shape_refusal_reason discarded;
    auto& refusal = detail ? *detail : discarded;
    refusal = KHAOZ_SHAPE_REFUSAL_NONE;
    const FpScope fp;
    if (!desc.leaves || desc.leaf_count == 0 || desc.leaf_count > Token::slot_count ||
        (!desc.vertices && desc.vertex_count != 0) || (!desc.indices && desc.index_count != 0))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const std::span all_points(desc.vertices, desc.vertex_count);
    const std::span all_indices(desc.indices, desc.index_count);
    auto geometry = std::make_shared<RepresentedGeometry>();
    geometry->leaves.reserve(desc.leaf_count);
    geometry->records.reserve(desc.leaf_count);
    geometry->manifest.reserve(desc.leaf_count);
    JPH::StaticCompoundShapeSettings compound;
    for (uint32_t id = 0; id < desc.leaf_count; ++id) {
        const auto& leaf = desc.leaves[id];
        const bool mesh = leaf.kind == KHAOZ_SHAPE_MESH;
        if (!valid_pose(leaf.pose) || !finite(leaf.parameters))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (!valid_range(desc.vertex_count, leaf.first_vertex, leaf.vertex_count) ||
            !valid_range(desc.index_count, leaf.first_index, leaf.index_count)) {
            if (mesh)
                refusal = KHAOZ_SHAPE_REFUSAL_INVALID_MESH_INPUT;
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        if (mesh && desc.leaf_count != 1) {
            refusal = KHAOZ_SHAPE_REFUSAL_UNSUPPORTED_SHAPE;
            return KHAOZ_ERROR_UNSUPPORTED;
        }
        const auto points = all_points.subspan(leaf.first_vertex, leaf.vertex_count);
        const auto indices = all_indices.subspan(leaf.first_index, leaf.index_count);
        if (!std::all_of(points.begin(), points.end(), finite)) {
            if (mesh)
                refusal = KHAOZ_SHAPE_REFUSAL_INVALID_MESH_INPUT;
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        khaoz_geometry_leaf row{};
        row.leaf_id = id;
        row.kind = leaf.kind;
        const auto solver = cook_leaf(leaf, points, indices, *geometry, row, refusal);
        if (!solver)
            return leaf.kind == KHAOZ_SHAPE_HULL || leaf.kind == KHAOZ_SHAPE_MESH ? KHAOZ_ERROR_UNSUPPORTED
                                                                                  : KHAOZ_ERROR_INVALID_ARGUMENT;

        auto position = to_vec(leaf.pose.position);
        const auto rotation = to_quat(leaf.pose.orientation).Normalized();
        if (row.kind == KHAOZ_SHAPE_CYLINDER)
            position += rotation * JPH::Vec3(0, row.parameters.y * 0.5f, 0);
        if (!finite(from_vec(position)) || !valid_bounds(solver->GetLocalBounds()))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (desc.leaf_count > 1)
            compound.AddShape(position, rotation, solver.GetPtr(), id);
        row.pose = {from_vec(position + rotation * solver->GetCenterOfMass()), from_quat(rotation)};
        geometry->leaves.push_back({solver, position, rotation});
        geometry->records.push_back(row);
        khaoz_geometry_manifest manifest{id, row.kind, 1, 0};
        if (const auto partition = geometry->partitions.find(id); partition != geometry->partitions.end()) {
            partition->second.leaf_pose = leaf.pose;
            manifest.feature_count = partition->second.face_count;
            manifest.vertex_entries = partition->second.vertex_entries;
        } else if (row.kind == KHAOZ_SHAPE_HULL) {
            const auto& hull = static_cast<const JPH::ConvexHullShape&>(*solver);
            manifest.feature_count = hull.GetNumFaces();
            for (uint32_t i = 0; i < manifest.feature_count; ++i)
                manifest.vertex_entries += hull.GetNumVerticesInFace(i);
        } else if (mesh) {
            manifest.feature_count = uint32_t(geometry->triangles.size());
        } else if (row.kind == KHAOZ_SHAPE_BOX) {
            manifest.feature_count = 6;
        } else if (row.kind == KHAOZ_SHAPE_CYLINDER) {
            manifest.feature_count = 3;
        }
        geometry->manifest.push_back(manifest);
    }

    const auto root = cook_root(compound, *geometry);
    if (!root || !valid_bounds(root->GetLocalBounds())) {
        refusal = KHAOZ_SHAPE_REFUSAL_UNSUPPORTED_SHAPE;
        return KHAOZ_ERROR_UNSUPPORTED;
    }
    for (auto& row : geometry->records) {
        const auto& leaf = geometry->leaves[row.leaf_id];
        const khaoz_pose represented{from_vec(root->GetCenterOfMass() + leaf.position_com), from_quat(leaf.rotation)};
        if (!valid_pose(represented) || !audit_leaf_pose(*leaf.solver, row.pose, represented, row.max_vertex_error)) {
            refusal = KHAOZ_SHAPE_REFUSAL_GEOMETRY_AUDIT_FAILED;
            return KHAOZ_ERROR_UNSUPPORTED;
        }
        geometry->box_faces.include(leaf);
        row.pose = represented;
    }
    geometry->source.leaves.assign(desc.leaves, desc.leaves + desc.leaf_count);
    if (!all_points.empty())
        geometry->source.vertices.assign(all_points.begin(), all_points.end());
    if (!all_indices.empty())
        geometry->source.indices.assign(all_indices.begin(), all_indices.end());
    output = {root, std::move(geometry)};
    return KHAOZ_OK;
}

void UnassignedBodyDeleter::operator()(JPH::Body* body) const noexcept { bodies->DestroyBodyWithoutID(body); }

UnassignedBody stage_body(JPH::BodyInterface& bodies, const PreparedShape& shape, const BodyInstall& install,
                          const khaoz_rigid_motion* initial, BodyPoseSource source) {
    const FpScope fp;
    const auto motion = motion_type(install.mobility);
    if (!valid_body_install(install))
        throw BodyInstallRefusal{KHAOZ_ERROR_INVALID_ARGUMENT};
    if (!shape.solver || !shape.geometry || (motion == JPH::EMotionType::Dynamic && shape.solver->MustBeStatic()))
        throw BodyInstallRefusal{BodyInstallRefusal::Detail{
            .status = KHAOZ_ERROR_UNSUPPORTED, .reason = static_cast<uint32_t>(KHAOZ_SHAPE_REFUSAL_UNSUPPORTED_SHAPE)}};

    const auto layer = motion == JPH::EMotionType::Static ? static_layer : moving_layer;
    const auto orientation = to_quat(install.pose.orientation);
    const auto rotation = source == BodyPoseSource::authored ? orientation.Normalized() : orientation;
    JPH::BodyCreationSettings settings(shape.solver.GetPtr(), to_vec(install.pose.position), rotation, motion, layer);
    settings.mFriction = install.friction;
    settings.mRestitution = install.restitution;
    settings.mUserData = install.logical_id;
    settings.mLinearDamping = 0;
    settings.mAngularDamping = 0;
    settings.mMaxLinearVelocity = max_rigid_speed;
    settings.mMaxAngularVelocity = max_rigid_speed;
    settings.mAllowSleeping = motion == JPH::EMotionType::Dynamic && (!initial || initial->sleep_threshold != 0);
    if (initial) {
        if (!finite(initial->linear_velocity) || !finite(initial->angular_velocity) ||
            !std::isfinite(initial->sleep_threshold))
            throw BodyInstallRefusal{KHAOZ_ERROR_INVALID_ARGUMENT};
        settings.mLinearVelocity = to_vec(initial->linear_velocity);
        settings.mAngularVelocity = to_vec(initial->angular_velocity);
        if (!supported_rigid_speed(settings.mLinearVelocity) || !supported_rigid_speed(settings.mAngularVelocity))
            throw BodyInstallRefusal{BodyInstallRefusal::Detail{
                .status = KHAOZ_ERROR_INVALID_ARGUMENT,
                .reason = static_cast<uint32_t>(KHAOZ_DYNAMICS_REFUSAL_VELOCITY_MAGNITUDE_OUT_OF_RANGE)}};
    }
    if (motion == JPH::EMotionType::Kinematic) {
        // Jolt initializes mass and inertia even for kinematic meshes, which provide neither.
        settings.mOverrideMassProperties = JPH::EOverrideMassProperties::MassAndInertiaProvided;
        settings.mMassPropertiesOverride.mMass = 1.0f;
        settings.mMassPropertiesOverride.mInertia = JPH::Mat44::sIdentity();
    } else if (motion == JPH::EMotionType::Dynamic) {
        settings.mOverrideMassProperties = JPH::EOverrideMassProperties::CalculateInertia;
        settings.mMassPropertiesOverride.mMass = install.mass;
        const auto properties = settings.GetMassProperties();
        const auto& inertia = properties.mInertia;
        if (!finite(from_vec(inertia.GetColumn3(0))) || !finite(from_vec(inertia.GetColumn3(1))) ||
            !finite(from_vec(inertia.GetColumn3(2))) || inertia.GetColumn3(0).GetX() <= 0 ||
            inertia.GetColumn3(1).GetY() <= 0 || inertia.GetColumn3(2).GetZ() <= 0)
            throw BodyInstallRefusal{
                BodyInstallRefusal::Detail{.status = KHAOZ_ERROR_UNSUPPORTED,
                                           .reason = static_cast<uint32_t>(KHAOZ_SHAPE_REFUSAL_UNSUPPORTED_SHAPE)}};
    }
    UnassignedBody body(bodies.CreateBodyWithoutID(settings), {&bodies});
    if (!body)
        throw BodyInstallRefusal{KHAOZ_ERROR_OUT_OF_MEMORY};
    const PlacedGeometry placed{shape.geometry,
                                body->GetCenterOfMassPosition(),
                                body->GetRotation(),
                                install.logical_id,
                                0,
                                install.mobility,
                                install.layer_mask,
                                shape.solver->GetCenterOfMass()};
    if (!valid_bounds(body->GetWorldSpaceBounds()) || !capture_leaf_bounds(nullptr, placed, 0))
        throw BodyInstallRefusal{KHAOZ_ERROR_INVALID_ARGUMENT};
    return body;
}

const BodyEntry* World::find_body(uint64_t logical_id) const noexcept {
    const auto entry = logical_ids_.find(logical_id);
    const BodyEntry* body = nullptr;
    if (entry != logical_ids_.end())
        bodies_.find(entry->second, body);
    return body;
}

khaoz_token World::install_body(const PreparedShape& shape, const BodyInstall& install,
                                const khaoz_rigid_motion* initial) {
    const FpScope fp;
    if (faulted_)
        throw BodyInstallRefusal{KHAOZ_ERROR_FAULTED};
    if (pending_.id != 0 || logical_ids_.contains(install.logical_id))
        throw BodyInstallRefusal{KHAOZ_ERROR_INVALID_ARGUMENT};
    if (physics_.GetNumBodies() >= body_capacity_ || generation_ == UINT64_MAX)
        throw BodyInstallRefusal{KHAOZ_ERROR_INSUFFICIENT_CAPACITY};

    HandleTable<BodyEntry, HandleKind::body>::Reservation slots(bodies_);
    const auto reserved = slots.take();
    if (reserved == 0)
        throw BodyInstallRefusal{KHAOZ_ERROR_INSUFFICIENT_CAPACITY};

    auto& solver = physics_.GetBodyInterface();
    auto staged = stage_body(solver, shape, install, initial);
    auto placement = std::make_shared<InstallPlacement>(InstallPlacement{
        origin_, from_vec(staged->GetCenterOfMassPosition()), certify_install_placement(shape, install, *staged)});
    bodies_.reserve_new_slots(slots.new_slots());
    logical_ids_.reserve(logical_ids_.size() + 1);
    const bool partitioned = !shape.geometry->partitions.empty();
    if (partitioned)
        partitioned_bodies_.reserve(partitioned_bodies_.size() + 1);
    logical_ids_.emplace(install.logical_id, reserved);
    if (!solver.AssignBodyID(staged.get())) {
        logical_ids_.erase(install.logical_id);
        faulted_ = true;
        throw BodyInstallRefusal{KHAOZ_ERROR_INTERNAL};
    }

    try {
        const auto* body = staged.release();
        const auto id = body->GetID();
        body_order_.added(id);
        const auto token = bodies_.insert({id, install.logical_id, shape, install.layer_mask,
                                           initial ? initial->sleep_threshold : -1.0f, install.mass, next_body_order_++,
                                           install.pose, std::move(placement)});
        if (token != reserved)
            throw BodyInstallRefusal{KHAOZ_ERROR_INTERNAL};
        solver.AddBody(id, initial ? JPH::EActivation::Activate : JPH::EActivation::DontActivate);
        if (partitioned)
            partitioned_bodies_.push_back(
                {install.logical_id, install.pose, body->GetCenterOfMassPosition(), body->GetRotation()});
        ++generation_;
        return token;
    } catch (...) {
        faulted_ = true;
        throw;
    }
}

khaoz_status World::install_shape(const khaoz_shape_desc& desc, const BodyInstall& install,
                                  khaoz_installed_shape& result, khaoz_operation_error& error,
                                  const khaoz_rigid_motion* initial) {
    error = {install.logical_id, 0, 0, KHAOZ_SHAPE_REFUSAL_NONE};
    if (faulted_)
        return KHAOZ_ERROR_FAULTED;
    if (pending_.id != 0)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    PreparedShape shape;
    khaoz_shape_refusal_reason detail;
    if (const auto status = prepare_shape(desc, shape, &detail); status != KHAOZ_OK) {
        error.reason = detail;
        return status;
    }
    try {
        const auto body = install_body(shape, install, initial);
        result = {body, shape_token(body), generation_};
        error = {0, 0, UINT32_MAX, KHAOZ_SHAPE_REFUSAL_NONE};
        return KHAOZ_OK;
    } catch (const BodyInstallRefusal& refusal) {
        error.reason = refusal.reason;
        return refusal.status;
    }
}

} // namespace khaoz::physics
