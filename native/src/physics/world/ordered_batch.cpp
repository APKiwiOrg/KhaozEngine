#include "world.hpp"

#include "fp_scope.hpp"

#include <Jolt/Physics/Body/BodyCreationSettings.h>
#include <Jolt/Physics/Collision/Shape/BoxShape.h>

#include <cmath>
#include <cstring>
#include <unordered_set>
#include <variant>

namespace khaoz::physics {
namespace {

using BodyReservations = HandleTable<BodyEntry, HandleKind::body>::Reservation;

using LogicalIds = std::unordered_map<uint64_t, khaoz_token>;

struct UnassignedBodyDeleter {
    JPH::BodyInterface* bodies;
    void operator()(JPH::Body* body) const noexcept { bodies->DestroyBodyWithoutID(body); }
};

struct AddBox {
    std::unique_ptr<JPH::Body, UnassignedBodyDeleter> body;
    LogicalIds::node_type logical_key;
};

struct RemoveBody {
    khaoz_token token;
    uint64_t logical_id;
};

using PreparedOperation = std::variant<AddBox, RemoveBody>;

template <class Payload>
bool decode_payload(const khaoz_batch_view& view, const khaoz_operation& command, Payload& payload) {
    if (command.payload_size != sizeof(Payload) || command.payload_offset > view.payload_size ||
        command.payload_size > view.payload_size - command.payload_offset)
        return false;
    const auto* begin = static_cast<const unsigned char*>(view.payload) + command.payload_offset;
    std::memcpy(&payload, begin, sizeof(Payload));
    return true;
}

struct BatchPreflight {
    BatchPreflight(const khaoz_batch_view& view, JPH::PhysicsSystem& physics, khaoz_operation_error& error,
                   const HandleTable<BodyEntry, HandleKind::body>& installed, const LogicalIds& logical_ids,
                   uint32_t body_capacity)
        : view(view), error(error), installed(installed), logical_ids(logical_ids), slots(installed),
          bodies(physics.GetBodyInterfaceNoLock()), locks(physics.GetBodyLockInterfaceNoLock()),
          live_bodies(physics.GetNumBodies()), body_capacity(body_capacity) {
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
        const auto size = payload.half_extents;
        const auto q = payload.pose.orientation;
        const JPH::Quat rotation(q.x, q.y, q.z, q.w);
        if (payload.logical_id == 0 || !finite(size) || size.x <= 0 || size.y <= 0 || size.z <= 0 ||
            !finite(payload.pose.position) || !rotation.IsNormalized() || !std::isfinite(payload.friction) ||
            payload.friction < 0 || !std::isfinite(payload.restitution) || payload.restitution < 0 ||
            payload.restitution > 1)
            return KHAOZ_ERROR_INVALID_ARGUMENT;

        const auto key = presence.try_emplace(payload.logical_id, logical_ids.contains(payload.logical_id)).first;
        if (key->second)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (live_bodies >= body_capacity)
            return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        const auto token = slots.take();
        if (token == 0)
            return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;

        const auto shape = JPH::BoxShapeSettings(to_vec(size)).Create();
        if (shape.HasError())
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        JPH::BodyCreationSettings settings(shape.Get().GetPtr(), to_vec(payload.pose.position), rotation.Normalized(),
                                           JPH::EMotionType::Static, static_layer);
        settings.mFriction = payload.friction;
        settings.mRestitution = payload.restitution;
        settings.mUserData = payload.logical_id;
        std::unique_ptr<JPH::Body, UnassignedBodyDeleter> body(bodies.CreateBodyWithoutID(settings), {&bodies});
        if (!body)
            return KHAOZ_ERROR_OUT_OF_MEMORY;
        const auto& bounds = body->GetWorldSpaceBounds();
        if (!bounds.IsValid() || !finite(from_vec(bounds.mMin)) || !finite(from_vec(bounds.mMax)))
            return KHAOZ_ERROR_INVALID_ARGUMENT;

        auto node = detached_keys.extract(detached_keys.emplace(payload.logical_id, token).first);
        staged.emplace_back(AddBox{std::move(body), std::move(node)});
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

    khaoz_status remove_body(const khaoz_operation& command) {
        khaoz_remove_static payload{};
        if (!decode(command, payload))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        error.logical_id = payload.logical_id;
        error.token = payload.body.token;

        khaoz_token token;
        JPH::Body* body;
        if (const auto status = resolve_body(payload.body, token, body); status != KHAOZ_OK)
            return status;
        if (!body->IsStatic())
            return KHAOZ_ERROR_WRONG_KIND;
        if (body->GetUserData() != payload.logical_id)
            return KHAOZ_ERROR_INVALID_ARGUMENT;

        removed.insert(token);
        presence.insert_or_assign(payload.logical_id, false);
        slots.release(token);
        --live_bodies;
        staged.emplace_back(RemoveBody{token, payload.logical_id});
        return KHAOZ_OK;
    }

    const khaoz_batch_view& view;
    khaoz_operation_error& error;
    const HandleTable<BodyEntry, HandleKind::body>& installed;
    const LogicalIds& logical_ids;
    BodyReservations slots;
    JPH::BodyInterface& bodies;
    const JPH::BodyLockInterfaceNoLock& locks;
    uint32_t live_bodies;
    uint32_t body_capacity;
    size_t adds = 0;
    std::vector<PreparedOperation> staged;
    std::unordered_map<uint64_t, bool> presence;
    std::unordered_set<khaoz_token> removed;
    LogicalIds detached_keys;
};

khaoz_status execute_add(JPH::BodyInterface& bodies, HandleTable<BodyEntry, HandleKind::body>& installed,
                         LogicalIds& logical_ids, AddBox& add, khaoz_operation_result& output) {
    if (!bodies.AssignBodyID(add.body.get()))
        return KHAOZ_ERROR_INTERNAL;
    const auto id = add.body.release()->GetID();
    const auto logical_id = add.logical_key.key();
    bodies.AddBody(id, JPH::EActivation::DontActivate);
    const auto token = installed.insert({id, logical_id});
    if (token != add.logical_key.mapped() || !logical_ids.insert(std::move(add.logical_key)).inserted)
        return KHAOZ_ERROR_INTERNAL;
    output = {token, logical_id};
    return KHAOZ_OK;
}

khaoz_status execute_remove(JPH::BodyInterface& bodies, HandleTable<BodyEntry, HandleKind::body>& installed,
                            LogicalIds& logical_ids, const RemoveBody& remove) {
    const BodyEntry* body = nullptr;
    if (installed.find(remove.token, body) != KHAOZ_OK)
        return KHAOZ_ERROR_INTERNAL;
    bodies.RemoveBody(body->id);
    bodies.DestroyBody(body->id);
    installed.erase(remove.token);
    logical_ids.erase(remove.logical_id);
    return KHAOZ_OK;
}

} // namespace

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
    BatchPreflight preflight(batch, physics_, error, bodies_, logical_ids_, body_capacity_);
    for (uint32_t index = 0; index < batch.operation_count; ++index) {
        const auto command = batch.operations[index];
        error = {0, 0, index, 0};
        khaoz_status status;
        switch (command.tag) {
        case KHAOZ_OP_ADD_STATIC_BOX:
            status = preflight.add_box(command);
            break;
        case KHAOZ_OP_REMOVE_STATIC:
            status = preflight.remove_body(command);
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
    std::vector<khaoz_operation_result> outputs(batch.operation_count);

    try {
        for (uint32_t index = 0; index < batch.operation_count; ++index) {
            auto& entry = preflight.staged[index];
            khaoz_status status = KHAOZ_OK;
            if (auto* add = std::get_if<AddBox>(&entry)) {
                error = {add->logical_key.key(), 0, index, 0};
                status = execute_add(preflight.bodies, bodies_, logical_ids_, *add, outputs[index]);
            } else {
                const auto& remove = std::get<RemoveBody>(entry);
                error = {remove.logical_id, remove.token, index, 0};
                status = execute_remove(preflight.bodies, bodies_, logical_ids_, remove);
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
