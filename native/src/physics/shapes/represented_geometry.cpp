#include "physics/shapes/hull_contact_frame.hpp"
#include "physics/shapes/hull_correspondence.hpp"
#include "physics/world/world.hpp"

#include <Jolt/AABBTree/NodeCodec/NodeCodecQuadTreeHalfFloat.h>
#include <Jolt/AABBTree/TriangleCodec/TriangleCodecIndexed8BitPackSOA4Flags.h>
#include <Jolt/Core/StreamOut.h>
#include <Jolt/Physics/Body/Body.h>
#include <Jolt/Physics/Collision/Shape/ConvexHullShape.h>
#include <Jolt/Physics/Collision/Shape/MeshShape.h>
#include <Jolt/Physics/Collision/SortReverseAndStore.h>

#include <algorithm>
#include <array>
#include <cmath>
#include <cstring>
#include <limits>
#include <map>
#include <optional>

namespace khaoz::physics {
namespace {

constexpr float millimetres_per_metre = 1000;
constexpr double max_audit_error = 1.0 / millimetres_per_metre;

double distance(khaoz_vec3 a, khaoz_vec3 b) {
    return std::hypot(double(a.x) - b.x, double(a.y) - b.y, double(a.z) - b.z);
}

bool keep_error(double value, float& maximum) {
    if (!std::isfinite(value) || value > max_audit_error)
        return false;
    auto rounded = float(value);
    if (double(rounded) < value)
        rounded = std::nextafter(rounded, std::numeric_limits<float>::infinity());
    maximum = std::max(rounded, maximum);
    return true;
}

struct HullFace {
    khaoz_vec3 normal;
    std::vector<uint32_t> winding;
    std::vector<uint32_t> sorted;
};

using NodeCodec = JPH::NodeCodecQuadTreeHalfFloat;
using TriangleCodec = JPH::TriangleCodecIndexed8BitPackSOA4Flags;

struct MeshAudit {
    const JPH::MeshShape& mesh;
    std::span<const khaoz_vec3> points;
    std::span<const uint32_t> indices;
    std::vector<khaoz_geometry_triangle>& triangles;
    std::vector<bool> expected;
    float& max_error;
    khaoz_shape_refusal_reason& refusal;
    uint32_t block_bits = 0;
    uint32_t count = 0;
    bool valid = true;

    bool ShouldAbort() const { return !valid; }
    bool ShouldVisitNode(int) const { return true; }

    int VisitNodes(JPH::Vec4Arg min_x, JPH::Vec4Arg min_y, JPH::Vec4Arg min_z, JPH::Vec4Arg max_x, JPH::Vec4Arg max_y,
                   JPH::Vec4Arg max_z, JPH::UVec4& properties, int) const {
        const auto valid_axes =
            JPH::UVec4::sOr(JPH::UVec4::sOr(JPH::Vec4::sLess(min_x, max_x), JPH::Vec4::sLess(min_y, max_y)),
                            JPH::Vec4::sLess(min_z, max_z));
        return JPH::CountAndSortTrues(valid_axes, properties);
    }

    // NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Jolt fixes this callback signature.
    void VisitTriangles(const TriangleCodec::DecodingContext& codec, const void* block, int size, uint32_t block_id) {
        constexpr uint32_t triangle_bits = 3;
        if (size < 1 || uint32_t(size) > (1u << triangle_bits)) {
            valid = false;
            return;
        }
        const auto prefix = JPH::SubShapeIDCreator().PushID(block_id, block_bits);
        for (int i = 0; i < size; ++i) {
            const auto id = prefix.PushID(uint32_t(i), triangle_bits).GetID();
            const uint32_t feature = mesh.GetTriangleUserData(id);
            if (feature >= expected.size() || !expected[feature]) {
                valid = false;
                return;
            }
            JPH::Vec3 a, b, c;
            codec.GetTriangle(block, uint32_t(i), a, c, b);
            const auto first = size_t(feature) * 3;
            const auto authored_a = points[indices[first]];
            const auto authored_b = points[indices[first + 1]];
            const auto authored_c = points[indices[first + 2]];
            const auto authored_direction =
                (to_vec(authored_c) - to_vec(authored_a)).Cross(to_vec(authored_b) - to_vec(authored_a));
            const auto normal = (c - a).Cross(b - a);
            if (normal.IsNearZero()) {
                refusal = KHAOZ_SHAPE_REFUSAL_COOKING_TRIANGLE_LOSS;
                valid = false;
                return;
            }
            const float winding = normal.Dot(authored_direction);
            if (!std::isfinite(winding) || winding <= 0 || !keep_error(distance(from_vec(a), authored_a), max_error) ||
                !keep_error(distance(from_vec(b), authored_b), max_error) ||
                !keep_error(distance(from_vec(c), authored_c), max_error)) {
                valid = false;
                return;
            }
            expected[feature] = false;
            triangles.push_back({0, feature, from_vec(a), from_vec(b), from_vec(c)});
            ++count;
        }
    }
};

// Jolt 5.7 MeshShape::SaveBinaryState exposes its packed tree after subtype, user data and byte count.
class MeshTreeStream final : public JPH::StreamOut {
  public:
    explicit MeshTreeStream(MeshAudit& audit) : audit_(audit) {}

    void WriteBytes(const void* data, size_t size) override {
        switch (field_++) {
        case 0: {
            JPH::EShapeSubType type{};
            valid_ = read(data, size, type) && type == JPH::EShapeSubType::Mesh;
            break;
        }
        case 1:
            valid_ = valid_ && size == sizeof(JPH::uint64);
            break;
        case 2:
            valid_ = valid_ && read(data, size, length_);
            break;
        case 3:
            valid_ = valid_ && size == length_ && size >= NodeCodec::HeaderSize + TriangleCodec::TriangleHeaderSize;
            if (valid_)
                decode(static_cast<const JPH::uint8*>(data));
            break;
        default:
            valid_ = false;
        }
    }

    bool IsFailed() const override { return !valid_; }
    bool complete() const { return valid_ && field_ == 4; }

  private:
    template <class T> static bool read(const void* data, size_t size, T& value) {
        if (size != sizeof(value))
            return false;
        std::memcpy(&value, data, size);
        return true;
    }

    void decode(const JPH::uint8* data) {
        NodeCodec::Header nodes;
        TriangleCodec::TriangleHeader triangles;
        std::memcpy(&nodes, data, sizeof(nodes));
        std::memcpy(&triangles, data + NodeCodec::HeaderSize, sizeof(triangles));
        audit_.block_bits = NodeCodec::DecodingContext::sTriangleBlockIDBits(&nodes);
        valid_ = audit_.mesh.GetSubShapeIDBitsRecursive() == audit_.block_bits + 3;
        if (!valid_)
            return;
        NodeCodec::DecodingContext context(&nodes);
        context.WalkTree(data, TriangleCodec::DecodingContext(&triangles), audit_);
    }

    MeshAudit& audit_;
    uint32_t field_ = 0;
    uint32_t length_ = 0;
    bool valid_ = true;
};

} // namespace

namespace {

bool is_primitive(const khaoz_geometry_leaf& row) {
    return row.kind != KHAOZ_SHAPE_HULL && row.kind != KHAOZ_SHAPE_MESH;
}

struct AuthoredLeafReference {
    Dyadic scale;
    ExactVector origin;
    std::array<ExactVector, 3> axes;
    ExactVector length_change;
    bool independent_length_change;

    AuthoredLeafReference(const ExactRotation& parent, JPH::Vec3Arg position, const khaoz_shape_leaf_desc& source,
                          const khaoz_geometry_leaf& row, JPH::Vec3Arg local_center)
        : independent_length_change(row.kind == KHAOZ_SHAPE_CAPSULE && source.parameters.y != row.parameters.y) {
        const ExactRotation local(to_quat(source.pose.orientation));
        scale = parent.norm * local.norm;
        const auto rotate = [&](JPH::Vec3Arg axis) { return parent.forward(local.forward(exact(axis))); };
        axes = {rotate(JPH::Vec3::sAxisX()), rotate(JPH::Vec3::sAxisY()), rotate(JPH::Vec3::sAxisZ())};
        origin = exact(position) * scale + parent.forward(exact(to_vec(source.pose.position))) * local.norm +
                 rotate(local_center);
        const Dyadic half(0.5f);
        if (row.kind == KHAOZ_SHAPE_CYLINDER)
            origin = origin + axes[1] * (Dyadic(source.parameters.y) * half);
        if (row.kind == KHAOZ_SHAPE_CYLINDER || row.kind == KHAOZ_SHAPE_CAPSULE)
            length_change = axes[1] * ((Dyadic(source.parameters.y) - Dyadic(row.parameters.y)) * half);
    }

    Dyadic squared_displacement(const JPH::Mat44& transform, const std::array<Dyadic, 3>& extents) const {
        const auto translation = origin - exact(transform.GetTranslation()) * scale;
        std::array<ExactVector, 3> offsets;
        for (uint32_t axis = 0; axis < axes.size(); ++axis)
            offsets[axis] = (axes[axis] - exact(transform.GetColumn3(axis)) * scale) * extents[axis];
        if (!independent_length_change)
            offsets[1] = offsets[1] + length_change;

        Dyadic maximum;
        const auto include = [&maximum](const ExactVector& offset) {
            auto squared = dot(offset, offset);
            if ((squared - maximum).sign() > 0)
                maximum = std::move(squared);
        };
        for (uint32_t corner = 0; corner < 8; ++corner) {
            auto offset = translation;
            for (uint32_t axis = 0; axis < offsets.size(); ++axis)
                offset = (corner & (1u << axis)) ? offset + offsets[axis] : offset - offsets[axis];
            // A capsule's axial length offset varies independently of its radial surface offset.
            if (independent_length_change) {
                include(offset + length_change);
                include(offset - length_change);
            } else {
                include(offset);
            }
        }
        return maximum;
    }
};

float outward_distance(const Dyadic& squared_distance, const Dyadic& scale_squared) {
    const double distance = std::sqrt(squared_distance.approximate_quotient(scale_squared));
    if (distance > std::numeric_limits<float>::max())
        return std::numeric_limits<float>::infinity();
    float rounded = float(distance);
    // The quotient seeds the bound. The exact square decides its outward rounding.
    while (std::isfinite(rounded) && (squared_distance - Dyadic(rounded) * Dyadic(rounded) * scale_squared).sign() > 0)
        rounded = std::nextafter(rounded, std::numeric_limits<float>::infinity());
    return rounded;
}

bool keep_primitive_error(const Dyadic& squared_distance, const Dyadic& scale, float& error) {
    if (squared_distance.sign() == 0)
        return true;
    const auto scale_squared = scale * scale;
    const Dyadic squared_millimetres(millimetres_per_metre * millimetres_per_metre);
    if ((squared_distance * squared_millimetres - scale_squared).sign() > 0)
        return false;
    error = std::max(error, outward_distance(squared_distance, scale_squared));
    return true;
}

} // namespace

InstallPlacement certify_install_placement(const PreparedShape& shape, const BodyInstall& install,
                                           const JPH::Body& body, khaoz_vec3 origin) {
    const auto& geometry = *shape.geometry;
    const auto body_center = body.GetCenterOfMassPosition();
    InstallPlacement placement{install.pose, origin, from_vec(body_center), {}, {}};
    const auto body_position = to_vec(install.pose.position);
    const auto frame = to_vec(origin);
    for (uint32_t axis = 0; axis < 3; ++axis)
        placement.authored_absolute_position[axis] = AbsoluteCoordinate::sum(body_position[axis], frame[axis]);
    const bool stationary = install.mobility == KHAOZ_MOBILITY_STATIC;
    if (!stationary && std::ranges::none_of(geometry.records, is_primitive))
        return placement;
    const auto source_rotation = to_quat(install.pose.orientation);
    const auto body_rotation = body.GetRotation();
    const auto collision_body = JPH::Mat44::sRotationTranslation(body_rotation, body_center);
    std::optional<ExactRotation> authored_body;
    placement.errors.resize(geometry.records.size());
    for (const auto& row : geometry.records) {
        const bool primitive = is_primitive(row);
        if (!primitive && !stationary)
            continue;
        const auto& leaf = geometry.leaves[row.leaf_id];
        const auto& source = geometry.source.leaves[row.leaf_id];
        auto& error = placement.errors[row.leaf_id];
        error = row.max_vertex_error;
        const auto local_center = primitive ? JPH::Vec3::sZero() : leaf.solver->GetCenterOfMass();
        if (source_rotation == JPH::Quat::sIdentity() && body_rotation == source_rotation &&
            to_quat(source.pose.orientation) == source_rotation && leaf.rotation == source_rotation &&
            body_center == body_position && leaf.position_com == JPH::Vec3::sZero() &&
            local_center == JPH::Vec3::sZero() && to_vec(source.pose.position) == JPH::Vec3::sZero() &&
            source.parameters.y == row.parameters.y && row.kind != KHAOZ_SHAPE_CYLINDER)
            continue;

        if (!authored_body)
            authored_body.emplace(source_rotation);
        const AuthoredLeafReference reference(*authored_body, body_position, source, row, local_center);
        const auto center = body_center + body_rotation * leaf.position_com;
        const std::array transforms{JPH::Mat44::sRotationTranslation(body_rotation * leaf.rotation, center),
                                    collision_body *
                                        JPH::Mat44::sRotationTranslation(leaf.rotation, leaf.position_com)};
        const auto bounds = leaf.solver->GetLocalBounds();
        const auto upper = JPH::Vec3::sMax(bounds.mMax.Abs(), bounds.mMin.Abs());
        std::array extents{Dyadic(upper.GetX()), Dyadic(upper.GetY()), Dyadic(upper.GetZ())};
        if (row.kind == KHAOZ_SHAPE_CAPSULE)
            extents[1] = Dyadic(row.parameters.x) + Dyadic(row.parameters.y) * Dyadic(0.5f);
        float extra = 0;
        for (const auto& transform : transforms) {
            if (!finite(from_vec(transform.GetTranslation())))
                throw BodyInstallRefusal{BodyInstallRefusal::Detail{
                    .status = KHAOZ_ERROR_UNSUPPORTED, .reason = KHAOZ_SHAPE_REFUSAL_GEOMETRY_AUDIT_FAILED}};
            const auto squared = reference.squared_displacement(transform, extents);
            if (!primitive) {
                extra = std::max(extra, outward_distance(squared, reference.scale * reference.scale));
            } else if (!keep_primitive_error(squared, reference.scale, error)) {
                throw BodyInstallRefusal{BodyInstallRefusal::Detail{
                    .status = KHAOZ_ERROR_UNSUPPORTED, .reason = KHAOZ_SHAPE_REFUSAL_GEOMETRY_AUDIT_FAILED}};
            }
        }
        if (extra > 0) {
            const double total = double(error) + extra;
            error = total > std::numeric_limits<float>::max() ? std::numeric_limits<float>::infinity() : float(total);
            if (std::isfinite(error) && double(error) <= total)
                error = std::nextafter(error, std::numeric_limits<float>::infinity());
        }
    }
    return placement;
}

bool audit_leaf_pose(const JPH::Shape& shape, const khaoz_pose& requested, const khaoz_pose& represented,
                     float& error) {
    if (!valid_pose(requested))
        return false;
    const auto bounds = shape.GetLocalBounds();
    const auto requested_basis = JPH::Mat44::sRotation(to_quat(requested.orientation));
    const auto installed = JPH::Mat44::sRotation(to_quat(represented.orientation));
    const auto translation = to_vec(requested.position);
    const auto stored_translation = to_vec(represented.position);
    double max_drift = 0;
    for (uint32_t corner = 0; corner < 8; ++corner) {
        std::array<double, 3> offset{};
        for (uint32_t axis = 0; axis < 3; ++axis) {
            offset[axis] = double(translation[axis]) - stored_translation[axis];
            for (uint32_t column = 0; column < 3; ++column) {
                const auto extreme = (corner & (1u << column)) ? bounds.mMax[column] : bounds.mMin[column];
                offset[axis] +=
                    (double(requested_basis.GetColumn3(column)[axis]) - installed.GetColumn3(column)[axis]) * extreme;
            }
        }
        max_drift = std::max(max_drift, std::hypot(offset[0], offset[1], offset[2]));
    }
    return keep_error(double(error) + max_drift, error);
}

bool audit_mesh(const JPH::MeshShape& mesh, std::span<const khaoz_vec3> points, std::span<const uint32_t> indices,
                std::vector<bool> expected, size_t count, RepresentedGeometry& geometry, float& error,
                khaoz_shape_refusal_reason& refusal) {
    if (mesh.GetStats().mNumTriangles != count)
        return false;
    geometry.triangles.reserve(count);
    MeshAudit audit{mesh, points, indices, geometry.triangles, std::move(expected), error, refusal};
    MeshTreeStream stream(audit);
    mesh.SaveBinaryState(stream);
    if (!stream.complete() || !audit.valid || audit.count != count)
        return false;
    std::sort(geometry.triangles.begin(), geometry.triangles.end(),
              [](const auto& a, const auto& b) { return a.feature_id < b.feature_id; });
    geometry.mesh_ray_seams.prepare(geometry.triangles, points, indices);
    return true;
}

bool audit_hull(const JPH::ConvexHullShape& hull, std::span<const khaoz_vec3> points, RepresentedGeometry& geometry,
                float& error) {
    const auto point_count = hull.GetNumPoints();
    const auto face_count = hull.GetNumFaces();
    if (point_count < 4 || face_count < 4 || !std::isfinite(hull.GetVolume()) || hull.GetVolume() <= 0 ||
        hull.GetPlanes().size() != face_count)
        return false;

    std::vector<khaoz_geometry_vertex> vertices;
    vertices.reserve(point_count);
    std::vector<bool> matched(points.size());
    HullCorrespondence correspondence(hull.GetCenterOfMass());
    for (uint32_t index = 0; index < point_count; ++index) {
        const auto p = hull.GetPoint(index);
        size_t feature = 0;
        double best = std::numeric_limits<double>::infinity();
        for (size_t i = 0; i < points.size(); ++i) {
            const double delta = correspondence.vertex_error(points[i], p);
            if (delta < best) {
                feature = i;
                best = delta;
            }
        }
        if (!keep_error(best, error) || matched[feature])
            return false;
        matched[feature] = true;
        vertices.push_back({uint32_t(feature), from_vec(p)});
    }

    std::map<std::pair<uint32_t, uint32_t>, int> directed_edges;
    std::vector<bool> used(point_count);
    std::vector<HullFace> faces;
    faces.reserve(face_count);
    for (uint32_t i = 0; i < face_count; ++i) {
        const auto& plane = hull.GetPlanes()[i];
        const auto normal = plane.GetNormal();
        const auto count = hull.GetNumVerticesInFace(i);
        if (count < 3 || count > point_count || !normal.IsNormalized())
            return false;

        HullFace face{from_vec(normal), std::vector<uint32_t>(count), {}};
        if (hull.GetFaceVertices(i, count, face.winding.data()) != count)
            return false;
        auto polygon_normal = JPH::Vec3::sZero();
        face.sorted.reserve(count);
        for (uint32_t j = 0; j < count; ++j) {
            const auto a = face.winding[j];
            const auto b = face.winding[(j + 1) % count];
            if (a >= point_count || b >= point_count || a == b || ++directed_edges[{a, b}] != 1)
                return false;
            polygon_normal += hull.GetPoint(a).Cross(hull.GetPoint(b));
            used[a] = true;
            face.sorted.push_back(vertices[a].feature_id);
        }
        const auto alignment = polygon_normal.Dot(normal);
        if (!std::isfinite(alignment) || alignment <= 0)
            return false;

        std::sort(face.sorted.begin(), face.sorted.end());
        if (std::adjacent_find(face.sorted.begin(), face.sorted.end()) != face.sorted.end())
            return false;
        faces.push_back(std::move(face));
    }

    if (std::find(used.begin(), used.end(), false) != used.end())
        return false;
    for (const auto& [edge, occurrences] : directed_edges) {
        if (occurrences != 1 || !directed_edges.contains({edge.second, edge.first}))
            return false;
    }
    if (std::find(matched.begin(), matched.end(), false) != matched.end()) {
        for (const auto& face : faces)
            correspondence.add_face(vertices, face.winding);
        for (size_t i = 0; i < points.size(); ++i)
            if (!matched[i] && !keep_error(correspondence.solid_error(points[i]), error))
                return false;
    }
    std::sort(faces.begin(), faces.end(), [](const auto& a, const auto& b) { return a.sorted < b.sorted; });
    if (std::adjacent_find(faces.begin(), faces.end(),
                           [](const auto& a, const auto& b) { return a.sorted == b.sorted; }) != faces.end())
        return false;

    const auto leaf = uint32_t(geometry.leaves.size());
    for (uint32_t feature = 0; feature < faces.size(); ++feature) {
        const auto& face = faces[feature];
        if (geometry.vertices.size() > UINT32_MAX - face.winding.size())
            return false;
        geometry.faces.push_back(
            {leaf, feature, uint32_t(geometry.vertices.size()), uint32_t(face.winding.size()), face.normal});
        for (const auto index : face.winding)
            geometry.vertices.push_back(vertices[index]);
    }
    return true;
}

PlacedGeometry BodyEntry::place(const JPH::Body& body, khaoz_token token) const {
    return {shape.geometry,
            body.GetCenterOfMassPosition(),
            body.GetRotation(),
            logical_id,
            shape_token(token),
            mobility(body),
            layer_mask,
            body.GetShape()->GetCenterOfMass(),
            body.IsStatic() ? installation : nullptr,
            from_vec(body.GetCenterOfMassPosition())};
}

bool capture_leaf_bounds(std::vector<khaoz_leaf_evidence>* records, const PlacedGeometry& placed, uint64_t generation,
                         khaoz_vec3 origin) {
    const auto& leaves = placed.geometry->leaves;
    if (records && records->size() > UINT32_MAX - leaves.size())
        return false;
    auto id = uint32_t{0};
    for (const auto& leaf : leaves) {
        const auto rotation = placed.rotation * leaf.rotation;
        const auto center = placed.center + placed.rotation * leaf.position_com;
        const auto local = leaf.solver->GetLocalBounds();
        const auto bounds = local.Transformed(JPH::Mat44::sRotationTranslation(rotation, center));
        // Round outward across the float matrix and composed COM transforms, including cancellation.
        const auto magnitude = placed.center.Abs() +
                               JPH::Vec3::sReplicate(leaf.position_com.Abs().ReduceMax() +
                                                     JPH::Vec3::sMax(local.mMin.Abs(), local.mMax.Abs()).ReduceMax());
        const float partition_error =
            placed.geometry->partitions.contains(id) ? placed.geometry->records[id].max_vertex_error : 0;
        const auto padding =
            magnitude * (16 * std::numeric_limits<float>::epsilon()) + JPH::Vec3::sReplicate(partition_error);
        const auto lower = from_vec(bounds.mMin - padding);
        const auto upper = from_vec(bounds.mMax + padding);
        const auto infinity = std::numeric_limits<float>::infinity();
        const khaoz_vec3 minimum{std::nextafter(lower.x, -infinity), std::nextafter(lower.y, -infinity),
                                 std::nextafter(lower.z, -infinity)};
        const khaoz_vec3 maximum{std::nextafter(upper.x, infinity), std::nextafter(upper.y, infinity),
                                 std::nextafter(upper.z, infinity)};
        if (!finite(minimum) || !finite(maximum) || !finite(from_vec(center)) || !rotation.IsNormalized())
            return false;
        if (records)
            records->push_back({{placed.logical_id,
                                 placed.shape,
                                 generation,
                                 id,
                                 placed.mobility,
                                 {from_vec(center), from_quat(rotation)},
                                 minimum,
                                 maximum,
                                 placed.layer_mask},
                                static_authored_drift(placed, id, center, origin),
                                0});
        ++id;
    }
    return true;
}

khaoz_status copy_leaf_bounds(std::span<const khaoz_leaf_evidence> records, void* dst, uint32_t cap,
                              khaoz_counts& counts) {
    counts.required = uint32_t(records.size());
    if (cap < counts.required)
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    if (!records.empty() && !dst)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    auto* output = static_cast<std::byte*>(dst);
    for (const auto& record : records) {
        std::memcpy(output, &record.bounds, sizeof(record.bounds));
        output += sizeof(record.bounds);
    }
    counts.written = counts.required;
    return KHAOZ_OK;
}

khaoz_status World::shape_geometry(khaoz_token shape, GeometryRecordKind kind, void* dst, uint32_t cap,
                                   khaoz_counts& counts) const {
    if (faulted_)
        return KHAOZ_ERROR_FAULTED;
    if (const auto status = Token::check(shape, HandleKind::shape, identity_); status != KHAOZ_OK)
        return status;
    const BodyEntry* entry;
    const auto token = Token::make(identity_, HandleKind::body, Token::generation(shape), Token::slot(shape));
    if (const auto status = bodies_.find(token, entry); status != KHAOZ_OK)
        return status;
    const auto& geometry = *entry->shape.geometry;
    switch (kind) {
    case GeometryRecordKind::leaf: {
        const auto status = copy_records(std::span(geometry.records), dst, cap, counts);
        if (status != KHAOZ_OK)
            return status;
        auto* output = static_cast<char*>(dst);
        for (const auto& row : geometry.records) {
            if (entry->installation->errors.empty() || !is_primitive(row))
                continue;
            std::memcpy(output + row.leaf_id * sizeof(khaoz_geometry_leaf) +
                            offsetof(khaoz_geometry_leaf, max_vertex_error),
                        &entry->installation->errors[row.leaf_id], sizeof(float));
        }
        return KHAOZ_OK;
    }
    case GeometryRecordKind::face:
        return copy_records(std::span(geometry.faces), dst, cap, counts);
    case GeometryRecordKind::vertex:
        return copy_records(std::span(geometry.vertices), dst, cap, counts);
    case GeometryRecordKind::triangle:
        return copy_records(std::span(geometry.triangles), dst, cap, counts);
    case GeometryRecordKind::manifest:
        return copy_records(std::span(geometry.manifest), dst, cap, counts);
    default:
        return KHAOZ_ERROR_UNSUPPORTED;
    }
}

} // namespace khaoz::physics
