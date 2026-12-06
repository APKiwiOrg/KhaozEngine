#include "checkpoint_archive.hpp"
#include "physics/dynamics/spring_joint_axes.hpp"
#include "physics/world/fp_scope.hpp"
#include "physics/world/world.hpp"

#include <Jolt/Physics/Body/Body.inl>
#include <Jolt/Physics/Body/BodyCreationSettings.h>
#include <Jolt/Physics/Collision/Shape/EmptyShape.h>
#include <Jolt/Physics/Constraints/DistanceConstraint.h>
#include <Jolt/Physics/Constraints/HingeConstraint.h>
#include <Jolt/Physics/Constraints/SixDOFConstraint.h>
#include <Jolt/Physics/Constraints/SliderConstraint.h>

#include <cmath>
#include <unordered_set>

namespace khaoz::physics {
namespace {

template <class Archive, class Leaf> void leaf_description(Archive& ar, Leaf& leaf) {
    ar(leaf.kind, leaf.first_vertex, leaf.vertex_count, leaf.first_index, leaf.index_count, leaf.pose, leaf.parameters);
}

void save_shape(CheckpointWriter& out, const AuthoredShape& shape) {
    out.count(shape.leaves.size());
    for (const auto& leaf : shape.leaves)
        leaf_description(out, leaf);
    out.count(shape.vertices.size());
    for (const auto& point : shape.vertices)
        out(point);
    out.count(shape.indices.size());
    for (const auto index : shape.indices)
        out(index);
}

PreparedShape restore_shape(CheckpointReader& in) {
    AuthoredShape source;
    source.leaves.resize(in.count(64, Token::slot_count));
    for (auto& leaf : source.leaves)
        leaf_description(in, leaf);
    source.vertices.resize(in.count(12));
    for (auto& point : source.vertices)
        in(point);
    source.indices.resize(in.count(4));
    for (auto& index : source.indices)
        in(index);

    PreparedShape shape;
    if (prepare_shape(source.description(), shape) != KHAOZ_OK)
        throw InvalidCheckpoint{};
    return shape;
}

void save_installation_evidence(CheckpointWriter& out, const InstallPlacement& installation) {
    for (const auto coordinate : installation.authored_absolute_position)
        out(coordinate.head, coordinate.tail);
    out.count(installation.errors.size());
    for (float drift : installation.errors)
        out(drift);
}

struct RebuiltInstallation {
    InstallPlacement placement;
    JPH::Quat rotation;
};

RebuiltInstallation restore_installation(CheckpointReader& in, JPH::BodyInterface& solver, const PreparedShape& shape,
                                         const BodyInstall& install, khaoz_vec3 origin,
                                         const khaoz_rigid_motion* motion = nullptr) {
    if (!finite(origin))
        throw InvalidCheckpoint{};
    const auto staged = stage_body(solver, shape, install, motion);
    const auto authored_position = to_vec(install.pose.position);
    auto frame = JPH::Vec3::sZero();
    for (uint32_t axis = 0; axis < 3; ++axis) {
        AbsoluteCoordinate absolute;
        in(absolute.head, absolute.tail);
        const double offset = (absolute.head - authored_position[axis]) + absolute.tail;
        if (!std::isfinite(offset) || std::abs(offset) > std::numeric_limits<float>::max())
            throw InvalidCheckpoint{};
        frame.SetComponent(axis, float(offset));
        if (AbsoluteCoordinate::sum(authored_position[axis], frame[axis]) != absolute)
            throw InvalidCheckpoint{};
    }
    if (frame != to_vec(origin))
        throw InvalidCheckpoint{};
    const auto count = in.count(sizeof(float), shape.geometry->records.size());
    auto placement = certify_install_placement(shape, install, *staged, from_vec(frame));
    if (count != placement.errors.size())
        throw InvalidCheckpoint{};
    for (float certified : placement.errors) {
        float archived;
        in(archived);
        if (archived != certified)
            throw InvalidCheckpoint{};
    }
    return {std::move(placement), staged->GetRotation()};
}

template <class Table> void save_slots(CheckpointWriter& out, const Table& table) {
    const auto layout = table.checkpoint_layout();
    out(table.first_free_slot());
    out.count(layout.size());
    for (const auto& slot : layout)
        out(slot.next_free, slot.generation, slot.live);
}

template <class Table> void restore_slots(CheckpointReader& in, Table& table) {
    uint32_t free;
    in(free);
    std::vector<typename Table::SlotLayout> layout(in.count(7, Token::slot_count));
    for (auto& slot : layout)
        in(slot.next_free, slot.generation, slot.live);
    if (!table.restore_layout(layout, free))
        throw InvalidCheckpoint{};
}

template <class Archive, class Install> void body_install(Archive& ar, Install& data) {
    ar(data.logical_id, data.pose, data.mobility, data.layer_mask, data.friction, data.restitution, data.mass);
}

template <class Archive, class Entry> void constraint_fields(Archive& ar, Entry& entry) {
    ar(entry.token, entry.logical_id, entry.body_a, entry.body_b, entry.kind, entry.drive, entry.target,
       entry.reference, entry.max_speed, entry.max_force, entry.frequency, entry.damping);
}

template <class Archive, class Record> void body_record(Archive& ar, Record& row) {
    ar(row.logical_id, row.pose, row.linear_velocity, row.angular_velocity, row.sleeping);
}

template <class Archive, class Record> void contact_record(Archive& ar, Record& row) {
    ar(row.body_a, row.body_b, row.feature_a, row.feature_b, row.normal, row.witness_a, row.witness_b, row.penetration,
       row.point_count);
}

khaoz_pose body_pose(const JPH::Body& body) { return {from_vec(body.GetPosition()), from_quat(body.GetRotation())}; }

bool rigid_constraint_settings(std::span<const uint8_t> bytes, uint32_t kind) {
    uint32_t type;
    CheckpointReader header(bytes);
    header(type);
    const auto spring = JPH_RTTI(JPH::SixDOFConstraintSettings)->GetHash();
    switch (kind) {
    case KHAOZ_CONSTRAINT_BALL_SOCKET:
    case KHAOZ_CONSTRAINT_WELD:
        return type == spring;
    case KHAOZ_CONSTRAINT_HINGE:
        return type == spring || type == JPH_RTTI(JPH::HingeConstraintSettings)->GetHash();
    case KHAOZ_CONSTRAINT_SLIDER:
        return type == spring || type == JPH_RTTI(JPH::SliderConstraintSettings)->GetHash();
    case KHAOZ_CONSTRAINT_DISTANCE:
        return type == JPH_RTTI(JPH::DistanceConstraintSettings)->GetHash();
    default:
        return false;
    }
}

} // namespace

void World::save_topology(CheckpointWriter& out) const {
    const auto& settings = physics_.GetPhysicsSettings();
    out(generation_, origin_, next_body_order_, settings.mTimeBeforeSleep, settings.mPointVelocitySleepThreshold);
    out(tick_origin_);
    out.count(tick_rebases_.size());
    for (const auto frame : tick_rebases_)
        out(frame);
    save_bodies(out);
    save_constraints(out);
}

void World::restore_topology(CheckpointReader& in, std::vector<StaticCheckpointPose>& statics) {
    const FpScope fp;
    auto settings = physics_.GetPhysicsSettings();
    khaoz_vec3 saved_origin;
    in(generation_, saved_origin, next_body_order_, settings.mTimeBeforeSleep, settings.mPointVelocitySleepThreshold);
    if (!finite(saved_origin) || !std::isfinite(settings.mTimeBeforeSleep) || settings.mTimeBeforeSleep <= 0 ||
        !std::isfinite(settings.mPointVelocitySleepThreshold) || settings.mPointVelocitySleepThreshold <= 0)
        throw InvalidCheckpoint{};
    physics_.SetPhysicsSettings(settings);
    in(tick_origin_);
    if (!finite(tick_origin_))
        throw InvalidCheckpoint{};
    origin_ = tick_origin_;
    tick_rebases_.resize(in.count(sizeof(khaoz_vec3), generation_));
    for (auto& frame : tick_rebases_) {
        in(frame);
        const auto shift = to_vec(origin_) - to_vec(frame);
        if (!finite(frame) || !finite(from_vec(shift)) || shift == JPH::Vec3::sZero())
            throw InvalidCheckpoint{};
        origin_ = frame;
    }
    if (to_vec(origin_) != to_vec(saved_origin))
        throw InvalidCheckpoint{};
    restore_bodies(in, statics);
    restore_constraints(in);
}

void World::save_bodies(CheckpointWriter& out) const {
    out.count(body_order_.sequence.size());
    out.append(body_order_.sequence);
    out.count(body_order_.free.size());
    for (const auto index : body_order_.free)
        out(index);
    save_slots(out, bodies_);

    std::vector<std::pair<const BodyEntry*, khaoz_token>> ordered;
    ordered.reserve(logical_ids_.size());
    for (const auto& [id, token] : logical_ids_)
        ordered.emplace_back(find_body(id), token);
    std::ranges::sort(ordered, {}, [](const auto& row) { return row.first->insertion_order; });
    out.count(ordered.size());
    for (const auto& [entry, token] : ordered) {
        const JPH::BodyLockRead lock(physics_.GetBodyLockInterface(), entry->id);
        const auto& body = lock.GetBody();
        const khaoz_body_install install{entry->logical_id,  body_pose(body),       mobility(body), entry->layer_mask,
                                         body.GetFriction(), body.GetRestitution(), entry->mass};
        out(token, entry->id.GetIndex(), entry->insertion_order, entry->sleep_threshold);
        body_install(out, install);
        out(entry->installation->pose, entry->installation->origin, entry->installation->center);
        save_shape(out, entry->shape.geometry->source);
        save_installation_evidence(out, *entry->installation);
        if (body.IsStatic())
            out(from_vec(body.GetCenterOfMassPosition()));
    }

    JPH::BodyIDVector active;
    physics_.GetActiveBodies(JPH::EBodyType::RigidBody, active);
    out.count(active.size());
    for (const auto id : active)
        out(id.GetIndex());
}

void World::restore_bodies(CheckpointReader& in, std::vector<StaticCheckpointPose>& statics) {
    const auto sequence = in.take(in.count(1, body_capacity_));
    body_order_.sequence.assign(sequence.begin(), sequence.end());
    body_order_.free.resize(in.count(4, sequence.size()));
    std::vector<bool> ready(sequence.size(), false);
    for (auto& index : body_order_.free) {
        in(index);
        if (index >= ready.size() || ready[index])
            throw InvalidCheckpoint{};
        ready[index] = true;
    }
    restore_slots(in, bodies_);
    const auto count = in.count(84, sequence.size());
    if (count != sequence.size() - body_order_.free.size() || count != bodies_.live_slots())
        throw InvalidCheckpoint{};

    auto& solver = physics_.GetBodyInterface();
    const auto native_id = [&](uint32_t index) { return JPH::BodyID(index, sequence[index]); };
    uint64_t previous_order = 0;
    std::unordered_set<khaoz_token> filled;
    for (uint32_t row = 0; row < count; ++row) {
        khaoz_token source;
        uint32_t index;
        BodyEntry entry;
        khaoz_body_install install{};
        in(source, index, entry.insertion_order, entry.sleep_threshold);
        body_install(in, install);
        if (index >= ready.size() || ready[index] || Token::identity(source) != checkpoint_source_ ||
            !filled.insert(source).second || entry.insertion_order >= next_body_order_ ||
            (row != 0 && entry.insertion_order <= previous_order) || !valid_body_install(install))
            throw InvalidCheckpoint{};
        ready[index] = true;
        previous_order = entry.insertion_order;
        entry.id = native_id(index);
        entry.logical_id = install.logical_id;
        entry.layer_mask = install.layer_mask;
        entry.mass = install.mass;
        khaoz_vec3 install_origin, install_center;
        auto original = install;
        in(original.pose, install_origin, install_center);
        entry.shape = restore_shape(in);
        const khaoz_rigid_motion motion{{}, {}, entry.sleep_threshold};
        auto restored = restore_installation(in, solver, entry.shape, original, install_origin, &motion);
        if (to_vec(install_center) != to_vec(restored.placement.center))
            throw InvalidCheckpoint{};
        if (install.mobility == KHAOZ_MOBILITY_STATIC) {
            khaoz_vec3 center;
            in(center);
            if (!finite(center) || restored.rotation != to_quat(install.pose.orientation))
                throw InvalidCheckpoint{};
            statics.push_back({entry.id, install.pose.position, center, restored.rotation});
        }
        if (!entry.shape.geometry->partitions.empty())
            partitioned_bodies_.push_back(
                {entry.logical_id, original.pose, to_vec(restored.placement.center), restored.rotation});
        entry.installation = std::make_shared<InstallPlacement>(std::move(restored.placement));
        auto body = stage_body(solver, entry.shape, install, &motion, BodyPoseSource::checkpoint);
        if (!solver.AssignBodyID(body.get(), entry.id))
            throw InvalidCheckpoint{};
        solver.AddBody(body.release()->GetID(), JPH::EActivation::DontActivate);
        const auto token = checkpoint_token(source);
        auto* slot = bodies_.restore_slot(token);
        if (!slot || !logical_ids_.emplace(entry.logical_id, token).second)
            throw InvalidCheckpoint{};
        *slot = std::move(entry);
        checkpoint_bindings_.emplace(source, token);
        checkpoint_bindings_.emplace(shape_token(source), shape_token(token));
    }

    // Recreate the vacant Jolt slots so the next ordinary allocation gets the same ID and sequence.
    if (!body_order_.free.empty()) {
        const JPH::BodyCreationSettings dummy(new JPH::EmptyShape(), JPH::RVec3::sZero(), JPH::Quat::sIdentity(),
                                              JPH::EMotionType::Static, static_layer);
        for (const auto index : body_order_.free)
            if (!solver.CreateBodyWithID(native_id(index), dummy))
                throw InvalidCheckpoint{};
        for (const auto index : body_order_.free)
            solver.DestroyBody(native_id(index));
    }

    const auto active = in.count(4, count);
    std::vector<bool> activated(sequence.size(), false);
    for (uint32_t row = 0; row < active; ++row) {
        uint32_t index;
        in(index);
        if (index >= sequence.size() || activated[index])
            throw InvalidCheckpoint{};
        activated[index] = true;
        const auto id = native_id(index);
        const auto* body = physics_.GetBodyLockInterfaceNoLock().TryGetBody(id);
        if (!body || body->IsStatic())
            throw InvalidCheckpoint{};
        solver.ActivateBody(id);
    }
}

void World::save_constraints(CheckpointWriter& out) const {
    save_slots(out, constraints_);
    std::unordered_map<const JPH::Constraint*, const ConstraintEntry*> entries;
    constraints_.for_each([&](const auto& entry) { entries.emplace(entry->joint.GetPtr(), entry.get()); });
    const auto order = physics_.GetConstraints();
    out.count(order.size());
    for (const auto& joint : order) {
        const auto& entry = *entries.at(joint.GetPtr());
        constraint_fields(out, entry);
        if (entry.anchor)
            out(body_pose(*entry.anchor));
        CheckpointRecorder settings;
        entry.settings->SaveBinaryState(settings);
        out.blob(settings.bytes());
    }
}

void World::restore_constraints(CheckpointReader& in) {
    restore_slots(in, constraints_);
    const auto count = in.count(64, Token::slot_count);
    if (count != constraints_.live_slots())
        throw InvalidCheckpoint{};
    auto& solver = physics_.GetBodyInterface();
    std::unordered_set<khaoz_token> filled;
    std::unordered_set<uint64_t> logical_ids;
    for (uint32_t row = 0; row < count; ++row) {
        auto entry = std::make_shared<ConstraintEntry>();
        constraint_fields(in, *entry);
        if (Token::identity(entry->token) != checkpoint_source_ || !filled.insert(entry->token).second ||
            !logical_ids.insert(entry->logical_id).second || !constraint_drive_supported(*entry) ||
            (entry->body_a == 0 && entry->body_b == 0))
            throw InvalidCheckpoint{};
        const auto source_token = entry->token;
        entry->token = checkpoint_token(source_token);
        const auto resolve = [&](khaoz_token& source) -> JPH::Body* {
            if (source == 0) {
                khaoz_pose anchor;
                in(anchor);
                if (!valid_pose(anchor))
                    throw InvalidCheckpoint{};
                const JPH::BodyCreationSettings settings(new JPH::EmptyShape(), to_vec(anchor.position),
                                                         to_quat(anchor.orientation), JPH::EMotionType::Static,
                                                         static_layer);
                entry->anchor = UnassignedBody(solver.CreateBodyWithoutID(settings), {&solver});
                return entry->anchor.get();
            }
            if (Token::identity(source) != checkpoint_source_)
                throw InvalidCheckpoint{};
            source = checkpoint_token(source);
            const BodyEntry* body = nullptr;
            if (bodies_.find(source, body) != KHAOZ_OK)
                throw InvalidCheckpoint{};
            return physics_.GetBodyLockInterfaceNoLock().TryGetBody(body->id);
        };
        auto* a = resolve(entry->body_a);
        auto* b = resolve(entry->body_b);
        const auto bytes = in.blob();
        if (!rigid_constraint_settings(bytes, entry->kind))
            throw InvalidCheckpoint{};
        CheckpointRecorder settings(bytes);
        const auto decoded = JPH::ConstraintSettings::sRestoreFromBinaryState(settings);
        if (!a || !b || !decoded.IsValid() || !settings.consumed())
            throw InvalidCheckpoint{};
        entry->settings = JPH::DynamicCast<JPH::TwoBodyConstraintSettings>(decoded.Get());
        if (!entry->settings)
            throw InvalidCheckpoint{};
        if (const auto* spring = JPH::DynamicCast<JPH::SixDOFConstraintSettings>(decoded.Get())) {
            const JPH::SpringSettings tuning(JPH::ESpringMode::FrequencyAndDamping, entry->frequency, entry->damping);
            if (!SpringJointAxes::settings_match(*spring, entry->kind, tuning))
                throw InvalidCheckpoint{};
        }
        entry->joint = entry->settings->Create(*a, *b);
        auto* slot = constraints_.restore_slot(entry->token);
        if (!entry->joint || !slot)
            throw InvalidCheckpoint{};
        physics_.AddConstraint(entry->joint.GetPtr());
        *slot = std::move(entry);
        checkpoint_bindings_.emplace(source_token, (*slot)->token);
    }
}

bool World::restored_spring_motors_match() const {
    bool match = true;
    constraints_.for_each([&](const auto& entry) {
        if (match && entry->joint->GetSubType() == JPH::EConstraintSubType::SixDOF)
            match =
                SpringJointAxes::motor_states_match(static_cast<const JPH::SixDOFConstraint&>(*entry->joint), *entry);
    });
    return match;
}

void World::save_tick(CheckpointWriter& out) const {
    const auto& tick = completed_;
    out(tick.id, tick.leaves.empty() ? generation_ : tick.leaves.front().bounds.generation);
    out.count(tick.bodies.size());
    for (const auto& row : tick.bodies)
        body_record(out, row);
    out.count(tick.contacts.size());
    for (const auto& row : tick.contacts)
        contact_record(out, row);
    out.count(tick.solved_contacts().size());
    for (const auto& name : tick.solved_contacts()) {
        out.count(name.size());
        for (const auto byte : name)
            out(uint8_t(byte));
    }
    out.count(tick.leaf_placements.size());
    for (const auto& placed : tick.leaf_placements) {
        const auto* live = find_body(placed.logical_id);
        const bool shared = live && live->shape.geometry == placed.geometry;
        out(placed.logical_id, placed.shape, from_vec(placed.center), from_quat(placed.rotation), placed.mobility,
            placed.layer_mask, uint8_t(shared), placed.tick_solver_center);
        if (!shared) {
            save_shape(out, placed.geometry->source);
            if (placed.installation) {
                out(placed.installation->origin, placed.installation->center, placed.installation->pose);
                save_installation_evidence(out, *placed.installation);
            }
        }
    }
}

void World::restore_tick(CheckpointReader& in) {
    auto& tick = completed_;
    uint64_t leaf_generation;
    in(tick.id, leaf_generation);
    if (leaf_generation > generation_ || tick.id > generation_)
        throw InvalidCheckpoint{};
    tick.bodies.resize(in.count(64, body_capacity_));
    for (auto& row : tick.bodies)
        body_record(in, row);
    tick.contacts.resize(in.count(68));
    for (auto& row : tick.contacts)
        contact_record(in, row);
    const auto order_count = in.count(5);
    tick.solve_order_count = order_count;
    tick.solve_order.reserve(order_count);
    for (uint32_t i = 0; i < order_count; ++i) {
        const auto name = in.blob();
        if (name.empty())
            throw InvalidCheckpoint{};
        tick.solve_order.emplace_back(name.begin(), name.end());
    }
    const auto placements = in.count(53, body_capacity_);
    if (placements != tick.bodies.size())
        throw InvalidCheckpoint{};
    tick.leaf_placements.reserve(placements);
    for (uint32_t row = 0; row < placements; ++row) {
        PlacedGeometry placed;
        khaoz_pose pose;
        uint8_t shared;
        in(placed.logical_id, placed.shape, pose, placed.mobility, placed.layer_mask, shared,
           placed.tick_solver_center);
        if (!valid_pose(pose) || shared > 1 || (shared != 0) != checkpoint_bindings_.contains(placed.shape) ||
            Token::check(placed.shape, HandleKind::shape, checkpoint_source_) != KHAOZ_OK)
            throw InvalidCheckpoint{};
        placed.center = to_vec(placed.tick_solver_center);
        auto frame = to_vec(tick_origin_);
        for (const auto origin : tick_rebases_) {
            placed.center += frame - to_vec(origin);
            frame = to_vec(origin);
        }
        const auto& body = tick.bodies[row];
        placed.rotation = to_quat(body.pose.orientation);
        if (placed.logical_id != body.logical_id || placed.center != to_vec(pose.position) ||
            placed.rotation != to_quat(pose.orientation))
            throw InvalidCheckpoint{};
        placed.shape = checkpoint_token(placed.shape);
        if (shared != 0) {
            const auto* live = find_body(placed.logical_id);
            if (!live || shape_token(logical_ids_.at(placed.logical_id)) != placed.shape)
                throw InvalidCheckpoint{};
            placed.geometry = live->shape.geometry;
            placed.shape_center_of_mass = live->shape.solver->GetCenterOfMass();
            const JPH::BodyLockRead lock(physics_.GetBodyLockInterfaceNoLock(), live->id);
            if (!lock.SucceededAndIsInBroadPhase() || placed.mobility != mobility(lock.GetBody()))
                throw InvalidCheckpoint{};
            if (placed.mobility == KHAOZ_MOBILITY_STATIC) {
                if (placed.rotation != lock.GetBody().GetRotation() ||
                    placed.center != lock.GetBody().GetCenterOfMassPosition())
                    throw InvalidCheckpoint{};
                placed = live->place(lock.GetBody(), logical_ids_.at(placed.logical_id));
            }
        } else {
            auto shape = restore_shape(in);
            placed.shape_center_of_mass = shape.solver->GetCenterOfMass();
            if (placed.mobility == KHAOZ_MOBILITY_STATIC) {
                BodyInstall install{placed.logical_id, {}, placed.mobility, placed.layer_mask, 0, 0, 0};
                khaoz_vec3 install_origin, saved_center;
                in(install_origin, saved_center, install.pose);
                auto restored = restore_installation(in, physics_.GetBodyInterface(), shape, install, install_origin);
                if (to_vec(saved_center) != to_vec(restored.placement.center) || placed.rotation != restored.rotation)
                    throw InvalidCheckpoint{};
                placed.rotation = restored.rotation;
                placed.installation = std::make_shared<InstallPlacement>(std::move(restored.placement));
            }
            placed.geometry = std::move(shape.geometry);
        }
        placed.tick_solver_center = from_vec(placed.center);
        if (placed.center - placed.rotation * placed.shape_center_of_mass != to_vec(body.pose.position) ||
            !capture_leaf_bounds(&tick.leaves, placed, leaf_generation, origin_))
            throw InvalidCheckpoint{};
        tick.leaf_placements.push_back(std::move(placed));
    }
    tick_origin_ = origin_;
    tick_rebases_.clear();
}

} // namespace khaoz::physics
