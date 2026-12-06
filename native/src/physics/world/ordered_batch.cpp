#include "world.hpp"

#include "fp_scope.hpp"
#include "physics/dynamics/rigid_speed.hpp"

#include <algorithm>
#include <cmath>
#include <cstring>
#include <unordered_set>
#include <variant>

namespace khaoz::physics {
namespace {

using BodyReservations = HandleTable<BodyEntry, HandleKind::body>::Reservation;

using LogicalBodies = std::unordered_map<uint64_t, khaoz_token>;
constexpr uint32_t default_layer = 1;

struct AddBox {
    UnassignedBody body;
    PreparedShape shape;
    khaoz_pose install_pose;
    std::shared_ptr<InstallPlacement> installation;
    LogicalBodies::node_type logical_key;
};

struct RemoveBody {
    khaoz_token token;
    uint64_t logical_id;
};

struct ChangeVelocity {
    khaoz_set_dynamic_velocity value;
    uint64_t logical_id;
};

struct ChangeMaterial {
    khaoz_token token;
    uint64_t logical_id;
    float friction;
    float restitution;
};

struct AddConstraint {
    std::shared_ptr<ConstraintEntry> entry;
};

struct RemoveConstraint {
    std::shared_ptr<ConstraintEntry> entry;
};

struct TargetConstraint {
    std::shared_ptr<ConstraintEntry> entry;
    float target;
};

using ConstraintTable = HandleTable<std::shared_ptr<ConstraintEntry>, HandleKind::constraint>;
using PreparedOperation =
    std::variant<AddBox, RemoveBody, ChangeVelocity, ChangeMaterial, AddConstraint, RemoveConstraint, TargetConstraint>;

template <class Payload>
bool decode_payload(const khaoz_batch_view& view, const khaoz_operation& command, Payload& payload) {
    if (command.payload_size != sizeof(Payload) || command.payload_offset > view.payload_size ||
        command.payload_size > view.payload_size - command.payload_offset)
        return false;
    const auto* begin = static_cast<const unsigned char*>(view.payload) + command.payload_offset;
    std::memcpy(&payload, begin, sizeof(Payload));
    return true;
}

bool decode_target(const khaoz_batch_view& view, const khaoz_operation& command, khaoz_constraint_target& target) {
    return decode_payload(view, command, target) && target.reserved == 0 && std::isfinite(target.target);
}

bool decode_velocity(const khaoz_batch_view& view, const khaoz_operation& command,
                     khaoz_set_dynamic_velocity& velocity) {
    return decode_payload(view, command, velocity) && finite(velocity.linear) && finite(velocity.angular);
}

khaoz_status validate_velocity(const khaoz_set_dynamic_velocity& velocity, khaoz_operation_error& error) {
    if (supported_rigid_speed(to_vec(velocity.linear)) && supported_rigid_speed(to_vec(velocity.angular)))
        return KHAOZ_OK;
    error.reason = KHAOZ_DYNAMICS_REFUSAL_VELOCITY_MAGNITUDE_OUT_OF_RANGE;
    return KHAOZ_ERROR_INVALID_ARGUMENT;
}

void set_velocity(JPH::BodyInterface& bodies, JPH::BodyID id, const khaoz_set_dynamic_velocity& velocity) {
    bodies.SetLinearAndAngularVelocity(id, to_vec(velocity.linear), to_vec(velocity.angular));
    bodies.ActivateBody(id);
}

khaoz_status validate_target(const ConstraintEntry& entry, khaoz_operation_error& error) {
    error.logical_id = entry.logical_id;
    return entry.drive == KHAOZ_DRIVE_NONE ? KHAOZ_ERROR_INVALID_ARGUMENT : KHAOZ_OK;
}

void retarget(JPH::BodyInterface& bodies, ConstraintEntry& entry, float target) {
    entry.target = target;
    wake_constraint(bodies, entry);
}

struct BatchPreflight {
    BatchPreflight(const khaoz_batch_view& view, JPH::PhysicsSystem& physics, khaoz_operation_error& error,
                   const HandleTable<BodyEntry, HandleKind::body>& installed, const LogicalBodies& logical_ids,
                   uint32_t body_capacity, const ConstraintTable& constraints)
        : view(view), error(error), installed(installed), logical_ids(logical_ids), slots(installed),
          bodies(physics.GetBodyInterfaceNoLock()), locks(physics.GetBodyLockInterfaceNoLock()),
          live_bodies(physics.GetNumBodies()), body_capacity(body_capacity), constraints(constraints),
          joint_slots(constraints) {
        staged.reserve(view.operation_count);
    }

    template <class Payload> bool decode(const khaoz_operation& command, Payload& payload) const {
        return decode_payload(view, command, payload);
    }

    khaoz_status add_box(const khaoz_operation& command) {
        khaoz_static_box payload{};
        if (!decode(command, payload))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        error.logical_id = payload.logical_id;
        const BodyInstall install{payload.logical_id,
                                  payload.pose,
                                  KHAOZ_MOBILITY_STATIC,
                                  default_layer,
                                  payload.friction,
                                  payload.restitution,
                                  0};
        if (!valid_box(payload.half_extents) || !valid_body_install(install))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto key = presence.try_emplace(payload.logical_id, logical_ids.contains(payload.logical_id)).first;
        if (key->second)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (live_bodies >= body_capacity)
            return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        const auto token = slots.take();
        if (token == 0)
            return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;

        try {
            auto shape = prepare_box(payload.half_extents);
            auto body = stage_body(bodies, shape, install);
            auto placement = std::make_shared<InstallPlacement>(InstallPlacement{
                {}, from_vec(body->GetCenterOfMassPosition()), certify_install_placement(shape, install, *body)});
            auto node = detached_keys.extract(detached_keys.emplace(payload.logical_id, token).first);
            staged.emplace_back(
                AddBox{std::move(body), std::move(shape), install.pose, std::move(placement), std::move(node)});
        } catch (const BodyInstallRefusal& refusal) {
            error.reason = refusal.reason;
            return refusal.status;
        }
        key->second = true;
        ++live_bodies;
        ++adds;
        return KHAOZ_OK;
    }

    khaoz_status resolve_body(khaoz_reference reference, khaoz_token& token, JPH::Body*& body) const {
        token = reference.token;
        if (reference.reserved != 0 || (token != 0 && reference.operation_plus_one != 0))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (reference.operation_plus_one != 0) {
            if (reference.operation_plus_one > staged.size())
                return KHAOZ_ERROR_INVALID_ARGUMENT;
            const auto* earlier = std::get_if<AddBox>(&staged[reference.operation_plus_one - 1]);
            if (!earlier)
                return KHAOZ_ERROR_WRONG_KIND;
            token = earlier->logical_key.mapped();
            body = earlier->body.get();
        } else {
            const BodyEntry* entry = nullptr;
            if (const auto status = installed.find(token, entry); status != KHAOZ_OK)
                return status;
            body = locks.TryGetBody(entry->id);
            if (!body)
                return KHAOZ_ERROR_INTERNAL;
        }
        return removed.contains(token) ? KHAOZ_ERROR_STALE_HANDLE : KHAOZ_OK;
    }

    khaoz_status remove_body(const khaoz_operation& command, bool is_static) {
        khaoz_remove_static payload{};
        if (!decode(command, payload))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        error.logical_id = payload.logical_id;
        error.token = payload.body.token;

        khaoz_token token;
        JPH::Body* body;
        if (const auto status = resolve_body(payload.body, token, body); status != KHAOZ_OK)
            return status;
        if (body->IsStatic() != is_static)
            return KHAOZ_ERROR_WRONG_KIND;
        if (body->GetUserData() != payload.logical_id)
            return KHAOZ_ERROR_INVALID_ARGUMENT;

        if (!is_static)
            retire_body_joints(token);
        removed.insert(token);
        presence.insert_or_assign(payload.logical_id, false);
        slots.release(token);
        --live_bodies;
        staged.emplace_back(RemoveBody{token, payload.logical_id});
        return KHAOZ_OK;
    }

    khaoz_status change_velocity(const khaoz_operation& command) {
        khaoz_set_dynamic_velocity payload{};
        if (!decode_velocity(view, command, payload))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        error.token = payload.body;
        khaoz_token token;
        JPH::Body* body;
        if (const auto status = resolve_body({payload.body, 0, 0}, token, body); status != KHAOZ_OK)
            return status;
        error.logical_id = body->GetUserData();
        if (body->IsStatic())
            return KHAOZ_ERROR_WRONG_KIND;
        if (const auto status = validate_velocity(payload, error); status != KHAOZ_OK)
            return status;
        staged.emplace_back(ChangeVelocity{payload, body->GetUserData()});
        return KHAOZ_OK;
    }

    khaoz_status change_material(const khaoz_operation& command) {
        khaoz_set_body_material payload{};
        if (!decode(command, payload) || !std::isfinite(payload.friction) || payload.friction < 0 ||
            !std::isfinite(payload.restitution) || payload.restitution < 0 || payload.restitution > 1)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        error.token = payload.body.token;
        khaoz_token token;
        JPH::Body* body;
        if (const auto status = resolve_body(payload.body, token, body); status != KHAOZ_OK)
            return status;
        error.logical_id = body->GetUserData();
        staged.emplace_back(ChangeMaterial{token, body->GetUserData(), payload.friction, payload.restitution});
        return KHAOZ_OK;
    }

    khaoz_status add_joint(const khaoz_operation& command) {
        khaoz_constraint_desc payload{};
        if (!decode(command, payload))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        error.logical_id = payload.logical_id;
        JPH::Body* ends[2]{};
        const khaoz_token tokens[]{payload.a.body, payload.b.body};
        for (size_t i = 0; i < 2; ++i) {
            if (tokens[i] == 0)
                continue;
            error.token = tokens[i];
            khaoz_token resolved;
            if (const auto status = resolve_body({tokens[i], 0, 0}, resolved, ends[i]); status != KHAOZ_OK)
                return status;
            if (ends[i]->IsStatic())
                return KHAOZ_ERROR_WRONG_KIND;
        }
        error.token = 0;
        bool duplicate = false;
        visit_joints([&](const auto& entry) { duplicate |= entry->logical_id == payload.logical_id; });
        if (duplicate)
            return KHAOZ_ERROR_INVALID_ARGUMENT;

        auto entry = std::make_shared<ConstraintEntry>();
        if (const auto status = prepare_constraint(bodies, ends[0], ends[1], payload, *entry, error);
            status != KHAOZ_OK)
            return status;
        entry->token = joint_slots.take();
        if (entry->token == 0)
            return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        staged.emplace_back(AddConstraint{std::move(entry)});
        return KHAOZ_OK;
    }

    khaoz_status resolve_joint(khaoz_reference reference, std::shared_ptr<ConstraintEntry>& entry) const {
        if (reference.reserved != 0 || (reference.token != 0 && reference.operation_plus_one != 0))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (reference.operation_plus_one != 0) {
            if (reference.operation_plus_one > staged.size())
                return KHAOZ_ERROR_INVALID_ARGUMENT;
            const auto* earlier = std::get_if<AddConstraint>(&staged[reference.operation_plus_one - 1]);
            if (!earlier)
                return KHAOZ_ERROR_WRONG_KIND;
            entry = earlier->entry;
        } else {
            const std::shared_ptr<ConstraintEntry>* current = nullptr;
            if (const auto status = constraints.find(reference.token, current); status != KHAOZ_OK)
                return status;
            entry = *current;
        }
        return retired_joints.contains(entry->token) ? KHAOZ_ERROR_STALE_HANDLE : KHAOZ_OK;
    }

    khaoz_status remove_joint(const khaoz_operation& command) {
        khaoz_reference payload{};
        if (!decode(command, payload))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        error.token = payload.token;
        std::shared_ptr<ConstraintEntry> entry;
        if (const auto status = resolve_joint(payload, entry); status != KHAOZ_OK)
            return status;
        retired_joints.insert(entry->token);
        joint_slots.release(entry->token);
        staged.emplace_back(RemoveConstraint{std::move(entry)});
        return KHAOZ_OK;
    }

    khaoz_status target_joint(const khaoz_operation& command) {
        khaoz_constraint_target payload{};
        if (!decode_target(view, command, payload))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        error.token = payload.constraint.token;
        std::shared_ptr<ConstraintEntry> entry;
        if (const auto status = resolve_joint(payload.constraint, entry); status != KHAOZ_OK)
            return status;
        if (const auto status = validate_target(*entry, error); status != KHAOZ_OK)
            return status;
        staged.emplace_back(TargetConstraint{std::move(entry), payload.target});
        return KHAOZ_OK;
    }

    template <class Action> void visit_joints(Action action) const {
        const auto visit = [&](const auto& entry) {
            if (!retired_joints.contains(entry->token))
                action(entry);
        };
        constraints.for_each(visit);
        for (const auto& operation : staged)
            if (const auto* add = std::get_if<AddConstraint>(&operation))
                visit(add->entry);
    }

    void retire_body_joints(khaoz_token body) {
        std::vector<khaoz_token> joints;
        visit_joints([&](const auto& entry) {
            if (entry->body_a == body || entry->body_b == body)
                joints.push_back(entry->token);
        });
        std::sort(joints.begin(), joints.end(), [](auto a, auto b) { return Token::slot(a) < Token::slot(b); });
        for (const auto token : joints) {
            retired_joints.insert(token);
            joint_slots.release(token);
        }
    }

    const khaoz_batch_view& view;
    khaoz_operation_error& error;
    const HandleTable<BodyEntry, HandleKind::body>& installed;
    const LogicalBodies& logical_ids;
    BodyReservations slots;
    JPH::BodyInterface& bodies;
    const JPH::BodyLockInterface& locks;
    uint32_t live_bodies;
    uint32_t body_capacity;
    size_t adds = 0;
    std::vector<PreparedOperation> staged;
    std::unordered_map<uint64_t, bool> presence;
    std::unordered_set<khaoz_token> removed;
    LogicalBodies detached_keys;
    const ConstraintTable& constraints;
    ConstraintTable::Reservation joint_slots;
    std::unordered_set<khaoz_token> retired_joints;
};

khaoz_status execute_add(JPH::BodyInterface& bodies, HandleTable<BodyEntry, HandleKind::body>& installed,
                         LogicalBodies& logical_ids, AddBox& add, khaoz_operation_result& output,
                         CheckpointBodyOrder& order, uint64_t insertion_order) {
    if (!bodies.AssignBodyID(add.body.get()))
        return KHAOZ_ERROR_INTERNAL;
    const auto id = add.body.release()->GetID();
    const auto logical_id = add.logical_key.key();
    bodies.AddBody(id, JPH::EActivation::DontActivate);
    order.added(id);
    const auto token = installed.insert({id, logical_id, std::move(add.shape), default_layer, -1, 0, insertion_order,
                                         add.install_pose, std::move(add.installation)});
    if (token != add.logical_key.mapped() || !logical_ids.insert(std::move(add.logical_key)).inserted)
        return KHAOZ_ERROR_INTERNAL;
    output = {token, logical_id};
    return KHAOZ_OK;
}

khaoz_status execute_remove(JPH::BodyInterface& bodies, HandleTable<BodyEntry, HandleKind::body>& installed,
                            LogicalBodies& logical_ids, std::vector<PartitionedBody>& partitioned,
                            const RemoveBody& remove, CheckpointBodyOrder& order) {
    const BodyEntry* body = nullptr;
    if (installed.find(remove.token, body) != KHAOZ_OK)
        return KHAOZ_ERROR_INTERNAL;
    if (!body->shape.geometry->partitions.empty())
        std::erase_if(partitioned, [&](const auto& entry) { return entry.logical_id == remove.logical_id; });
    bodies.RemoveBody(body->id);
    bodies.DestroyBody(body->id);
    order.removed(body->id);
    installed.erase(remove.token);
    logical_ids.erase(remove.logical_id);
    return KHAOZ_OK;
}

} // namespace

khaoz_status World::apply_single_target(const khaoz_batch_view& batch, khaoz_operation_error& error) {
    error = {0, 0, 0, 0};
    khaoz_constraint_target target{};
    if (!decode_target(batch, batch.operations[0], target))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    error.token = target.constraint.token;
    if (target.constraint.reserved != 0 || target.constraint.operation_plus_one != 0)
        return KHAOZ_ERROR_INVALID_ARGUMENT;

    const std::shared_ptr<ConstraintEntry>* entry;
    if (const auto status = constraints_.find(target.constraint.token, entry); status != KHAOZ_OK)
        return status;
    if (const auto status = validate_target(**entry, error); status != KHAOZ_OK)
        return status;
    try {
        retarget(physics_.GetBodyInterfaceNoLock(), **entry, target.target);
    } catch (...) {
        faulted_ = true;
        throw;
    }

    ++generation_;
    batch.results[0] = {};
    error = {0, 0, UINT32_MAX, 0};
    return KHAOZ_OK;
}

khaoz_status World::apply_single_velocity(const khaoz_batch_view& batch, khaoz_operation_error& error) {
    error = {0, 0, 0, 0};
    khaoz_set_dynamic_velocity velocity{};
    if (!decode_velocity(batch, batch.operations[0], velocity))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    error.token = velocity.body;
    const BodyEntry* entry = nullptr;
    if (const auto status = bodies_.find(velocity.body, entry); status != KHAOZ_OK)
        return status;
    const auto* body = physics_.GetBodyLockInterfaceNoLock().TryGetBody(entry->id);
    if (!body)
        return KHAOZ_ERROR_INTERNAL;
    error.logical_id = body->GetUserData();
    if (body->IsStatic())
        return KHAOZ_ERROR_WRONG_KIND;
    if (const auto status = validate_velocity(velocity, error); status != KHAOZ_OK)
        return status;

    try {
        set_velocity(physics_.GetBodyInterfaceNoLock(), entry->id, velocity);
    } catch (...) {
        faulted_ = true;
        throw;
    }

    ++generation_;
    batch.results[0] = {};
    error = {0, 0, UINT32_MAX, 0};
    return KHAOZ_OK;
}

khaoz_status World::apply(const khaoz_batch_view& batch, khaoz_operation_error& error) {
    if (faulted_)
        return KHAOZ_ERROR_FAULTED;
    if (pending_.id != 0)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (batch.operation_count == 0)
        return KHAOZ_OK;
    if (!batch.operations || !batch.payload || !batch.results)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (batch.result_capacity < batch.operation_count)
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;

    if (generation_ == UINT64_MAX)
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;

    const FpScope fp;
    if (batch.operation_count == 1) {
        if (batch.operations[0].tag == KHAOZ_OP_SET_CONSTRAINT_TARGET)
            return apply_single_target(batch, error);
        if (batch.operations[0].tag == KHAOZ_OP_SET_DYNAMIC_VELOCITY)
            return apply_single_velocity(batch, error);
    }

    BatchPreflight preflight(batch, physics_, error, bodies_, logical_ids_, body_capacity_, constraints_);
    for (uint32_t index = 0; index < batch.operation_count; ++index) {
        const auto command = batch.operations[index];
        error = {0, 0, index, 0};
        khaoz_status status;
        switch (command.tag) {
        case KHAOZ_OP_ADD_STATIC_BOX:
            status = preflight.add_box(command);
            break;
        case KHAOZ_OP_REMOVE_STATIC:
            status = preflight.remove_body(command, true);
            break;
        case KHAOZ_OP_REMOVE_DYNAMIC:
            status = preflight.remove_body(command, false);
            break;
        case KHAOZ_OP_SET_DYNAMIC_VELOCITY:
            status = preflight.change_velocity(command);
            break;
        case KHAOZ_OP_SET_BODY_MATERIAL:
            status = preflight.change_material(command);
            break;
        case KHAOZ_OP_ADD_CONSTRAINT:
            status = preflight.add_joint(command);
            break;
        case KHAOZ_OP_REMOVE_CONSTRAINT:
            status = preflight.remove_joint(command);
            break;
        case KHAOZ_OP_SET_CONSTRAINT_TARGET:
            status = preflight.target_joint(command);
            break;
        default:
            status = KHAOZ_ERROR_UNSUPPORTED;
            break;
        }
        if (status != KHAOZ_OK)
            return status;
    }

    error = {0, 0, UINT32_MAX, 0};
    bodies_.reserve_new_slots(preflight.slots.new_slots());
    if (preflight.adds != 0)
        logical_ids_.reserve(logical_ids_.size() + preflight.adds);
    constraints_.reserve_new_slots(preflight.joint_slots.new_slots());
    std::vector<khaoz_operation_result> outputs(batch.operation_count);

    try {
        for (uint32_t index = 0; index < batch.operation_count; ++index) {
            auto& entry = preflight.staged[index];
            khaoz_status status = KHAOZ_OK;
            if (auto* add = std::get_if<AddBox>(&entry)) {
                error = {add->logical_key.key(), 0, index, 0};
                add->installation->origin = origin_;
                status = execute_add(preflight.bodies, bodies_, logical_ids_, *add, outputs[index], body_order_,
                                     next_body_order_++);
            } else if (const auto* remove = std::get_if<RemoveBody>(&entry)) {
                error = {remove->logical_id, remove->token, index, 0};
                if (batch.operations[index].tag == KHAOZ_OP_REMOVE_DYNAMIC)
                    remove_body_constraints(remove->token);
                status =
                    execute_remove(preflight.bodies, bodies_, logical_ids_, partitioned_bodies_, *remove, body_order_);
            } else if (const auto* velocity = std::get_if<ChangeVelocity>(&entry)) {
                const auto& command = velocity->value;
                error = {velocity->logical_id, command.body, index, 0};
                const BodyEntry* body;
                status = bodies_.find(command.body, body);
                if (status == KHAOZ_OK)
                    set_velocity(preflight.bodies, body->id, command);
            } else if (const auto* material = std::get_if<ChangeMaterial>(&entry)) {
                error = {material->logical_id, material->token, index, 0};
                const BodyEntry* body;
                status = bodies_.find(material->token, body);
                if (status == KHAOZ_OK) {
                    preflight.bodies.SetFriction(body->id, material->friction);
                    preflight.bodies.SetRestitution(body->id, material->restitution);
                }
            } else if (const auto* add_joint = std::get_if<AddConstraint>(&entry)) {
                const auto& constraint = add_joint->entry;
                error = {constraint->logical_id, constraint->token, index, 0};
                physics_.AddConstraint(constraint->joint.GetPtr());
                const auto token = constraints_.insert(constraint);
                outputs[index] = {token, constraint->logical_id};
                if (token != constraint->token)
                    status = KHAOZ_ERROR_INTERNAL;
                wake_constraint(preflight.bodies, *constraint);
            } else if (const auto* remove_joint = std::get_if<RemoveConstraint>(&entry)) {
                const auto& constraint = *remove_joint->entry;
                error = {constraint.logical_id, constraint.token, index, 0};
                remove_constraint(constraint);
            } else {
                const auto& target = std::get<TargetConstraint>(entry);
                error = {target.entry->logical_id, target.entry->token, index, 0};
                retarget(preflight.bodies, *target.entry, target.target);
            }
            if (status != KHAOZ_OK) {
                faulted_ = true;
                return status;
            }
        }
    } catch (...) {
        faulted_ = true;
        throw;
    }

    ++generation_;
    std::memcpy(batch.results, outputs.data(), outputs.size() * sizeof(outputs[0]));
    error = {0, 0, UINT32_MAX, 0};
    return KHAOZ_OK;
}

} // namespace khaoz::physics
