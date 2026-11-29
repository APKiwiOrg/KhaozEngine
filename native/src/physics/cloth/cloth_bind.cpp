#include "wearable_cloth.hpp"

#include "physics/world/fp_scope.hpp"

#include <Jolt/Physics/Body/Body.h>
#include <Jolt/Physics/SoftBody/SoftBodyContactListener.h>

#include <algorithm>
#include <array>
#include <cmath>
#include <numbers>
#include <unordered_set>

namespace khaoz::physics {
namespace {

bool nonnegative(float value) { return std::isfinite(value) && value >= 0; }

bool valid(const khaoz_cloth_bind_desc& d) {
    return d.nodes && d.node_count >= 3 && d.node_count <= 4096 && d.triangles && d.triangle_count != 0 &&
           d.triangle_count <= 8192 && (!d.edge_count || d.edges) && d.edge_count <= 32768 &&
           (!d.bend_count || d.bends) && d.bend_count <= 16384 && nonnegative(d.half_thickness) &&
           nonnegative(d.static_friction) && nonnegative(d.kinetic_friction) &&
           d.static_friction >= d.kinetic_friction && nonnegative(d.damping) && d.solver_iterations != 0 &&
           d.solver_iterations <= 64 && d.epoch != 0;
}

bool add_vertices(JPH::SoftBodySharedSettings& shared, const khaoz_cloth_bind_desc& d) {
    std::unordered_set<uint64_t> ids;
    for (uint32_t i = 0; i < d.node_count; ++i) {
        const auto& node = d.nodes[i];
        if (!finite(node.rest) || !finite(node.fitted) || !nonnegative(node.inverse_mass) ||
            !nonnegative(node.max_distance) || !nonnegative(node.backstop_distance) ||
            !nonnegative(node.backstop_radius) || !ids.insert(node.source_id).second)
            return false;

        shared.mVertices.emplace_back(JPH::Float3(node.rest.x, node.rest.y, node.rest.z), JPH::Float3(0, 0, 0),
                                      node.max_distance == 0 ? 0.0f : node.inverse_mass);
        shared.mInvBindMatrices.emplace_back(i, JPH::Mat44::sIdentity());
        auto& skin = shared.mSkinnedConstraints.emplace_back(
            i, node.max_distance, node.backstop_radius == 0 ? node.max_distance : node.backstop_distance,
            node.backstop_radius);
        skin.mWeights[0] = {i, 1.0f};
    }
    return true;
}

bool add_faces(JPH::SoftBodySharedSettings& shared, const khaoz_cloth_bind_desc& d) {
    std::vector<uint32_t> degree(d.node_count);
    for (const auto& face : std::span(d.triangles, d.triangle_count)) {
        if (std::max({face.a, face.b, face.c}) >= d.node_count || face.a == face.b || face.b == face.c ||
            face.a == face.c)
            return false;

        const auto a = to_vec(d.nodes[face.a].rest);
        const auto area = (to_vec(d.nodes[face.b].rest) - a).Cross(to_vec(d.nodes[face.c].rest) - a).LengthSq();
        if (!(area > 0) || !std::isfinite(area) || ++degree[face.a] > 255 || ++degree[face.b] > 255 ||
            ++degree[face.c] > 255)
            return false;
        shared.mFaces.emplace_back(face.a, face.b, face.c);
    }
    return std::ranges::all_of(degree, [](uint32_t valence) { return valence != 0; });
}

bool add_constraints(JPH::SoftBodySharedSettings& shared, const khaoz_cloth_bind_desc& d) {
    using Settings = JPH::SoftBodySharedSettings;
    const Settings::VertexAttributes defaults(0.0f, 0.0f, 1e-3f, Settings::ELRAType::GeodesicDistance);
    shared.CreateConstraints(&defaults, 1, Settings::EBendType::Dihedral);

    if (d.edge_count)
        shared.mEdgeConstraints.clear();
    for (const auto& edge : std::span(d.edges, d.edge_count)) {
        if (std::max(edge.a, edge.b) >= d.node_count || edge.a == edge.b || !(edge.rest_length > 0) ||
            !std::isfinite(edge.rest_length) || !nonnegative(edge.compliance))
            return false;
        auto& target = shared.mEdgeConstraints.emplace_back(edge.a, edge.b, edge.compliance);
        target.mRestLength = edge.rest_length;
    }

    if (d.bend_count)
        shared.mDihedralBendConstraints.clear();
    for (const auto& bend : std::span(d.bends, d.bend_count)) {
        std::array<uint32_t, 4> vertices{bend.a, bend.b, bend.opposite_a, bend.opposite_b};
        std::ranges::sort(vertices);
        if (vertices.back() >= d.node_count || std::adjacent_find(vertices.begin(), vertices.end()) != vertices.end() ||
            !std::isfinite(bend.rest_angle) || std::abs(bend.rest_angle) > std::numbers::pi_v<float> ||
            !nonnegative(bend.compliance))
            return false;
        auto& target = shared.mDihedralBendConstraints.emplace_back(bend.a, bend.b, bend.opposite_a, bend.opposite_b,
                                                                    bend.compliance);
        target.mInitialAngle = bend.rest_angle;
    }
    return true;
}

} // namespace

khaoz_status World::bind_cloth(const khaoz_cloth_bind_desc& desc, khaoz_token& token) {
    const FpScope fp;
    if (faulted_)
        return KHAOZ_ERROR_FAULTED;
    if (pending_.id || !valid(desc) || !std::isfinite(desc.density) || desc.density <= 0 ||
        !std::isfinite(desc.normal_air_drag) || desc.normal_air_drag < 0 ||
        !std::isfinite(desc.normal_air_drag / desc.density))
        return KHAOZ_ERROR_INVALID_ARGUMENT;

    JPH::Ref<JPH::SoftBodySharedSettings> settings = new JPH::SoftBodySharedSettings;
    if (!add_vertices(*settings, desc) || !add_faces(*settings, desc) || !add_constraints(*settings, desc))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (desc.material_coordinates) {
        settings->mEdgeConstraints.clear();
        settings->mDihedralBendConstraints.clear();
    }
    settings->CalculateSkinnedConstraintNormals();
    settings->Optimize();

    auto cloth = std::make_shared<WearableCloth>();
    cloth->epoch = desc.epoch;
    cloth->shared = settings;
    cloth->iterations = desc.material_coordinates ? 1 : desc.solver_iterations;
    if (desc.material_coordinates) {
        cloth->metric = std::make_unique<ClothMetric>();
        if (!cloth->metric->initialize(desc))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
    }
    cloth->half_thickness = desc.half_thickness;
    cloth->damping = desc.damping;
    cloth->air_decay = desc.normal_air_drag / desc.density;
    cloth->static_friction = desc.static_friction;
    cloth->kinetic_friction = desc.kinetic_friction;
    cloth->nodes.assign(desc.nodes, desc.nodes + desc.node_count);
    cloth->accepted.resize(desc.node_count);
    cloth->candidate.resize(desc.node_count);
    cloth->opening.resize(desc.node_count);
    cloth->solver_opening.resize(desc.node_count);
    cloth->setup_material();
    cloth->closing.resize(desc.node_count);
    cloth->joints.resize(desc.node_count);
    cloth->contacts.resize(desc.node_count);
    cloth->particle_witnesses.resize(desc.node_count);
    cloth->prior_velocity.resize(desc.node_count);
    cloth->support_motion.reserve(cloth_max_supports);
    cloth->supports.reserve(cloth_max_supports);
    for (uint32_t i = 0; i < desc.node_count; ++i) {
        const auto& node = desc.nodes[i];
        cloth->accepted[i] = {node.fitted, node.fitted, node.source_id, {0, {}, node.fitted, {}, {}, 0}, {}};
        cloth->opening[i] = node.fitted;
        cloth->solver_opening[i] = node.fitted;
    }

    HandleTable<std::shared_ptr<WearableCloth>, HandleKind::cloth>::Reservation reservation(cloth_);
    if (!reservation.take())
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    cloth_.reserve_new_slots(reservation.new_slots());
    wearable_cloth_.reserve(wearable_cloth_.size() + 1);
    auto& bodies = physics_.GetBodyInterface();
    if (!cloth_contacts_) {
        cloth_contacts_ = std::make_shared<CosmeticContacts>(wearable_cloth_);
        physics_.SetSoftBodyContactListener(cloth_contacts_.get());
    }
    auto body = cloth->create_body(bodies, cloth->opening);
    if (!body || !bodies.AssignBodyID(body.get()))
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;

    auto* installed = body.release();
    cloth->body = installed->GetID();
    body_order_.added(cloth->body);
    cloth->motion = static_cast<JPH::SoftBodyMotionProperties*>(installed->GetMotionProperties());
    bodies.AddBody(cloth->body, JPH::EActivation::Activate);
    token = cloth_.insert(cloth);
    wearable_cloth_.push_back(std::move(cloth));
    return KHAOZ_OK;
}

} // namespace khaoz::physics
