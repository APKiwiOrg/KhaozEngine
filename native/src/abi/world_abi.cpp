#include "abi_guard.hpp"
#include "khaoz/khaoz_world.h"
#include "physics/world/world.hpp"

namespace {

template <class F> khaoz_status with_world(khaoz_token token, F&& action) noexcept {
    return khaoz::abi::guard([&]() -> khaoz_status {
        std::shared_ptr<khaoz::physics::World> world;
        const auto status = khaoz::physics::World::acquire(token, world);
        if (status != KHAOZ_OK)
            return status;
        const std::lock_guard lock(world->mutex);
        if (world->destroyed)
            return KHAOZ_ERROR_STALE_HANDLE;
        return action(*world);
    });
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_physics_world_create(const khaoz_world_desc* desc, khaoz_token* world) {
    if (!world)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    *world = 0;
    if (!desc || desc->byte_size != sizeof(khaoz_world_desc))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::guard([&] { return khaoz::physics::World::create(*desc, *world); });
}

khaoz_status KHAOZ_CALL khaoz_physics_world_destroy(khaoz_token world) {
    return khaoz::abi::guard([&] { return khaoz::physics::World::destroy(world); });
}

khaoz_status KHAOZ_CALL khaoz_physics_apply(khaoz_token world, const khaoz_batch_view* batch,
                                            khaoz_operation_error* error) {
    if (!error)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    *error = {0, 0, UINT32_MAX, 0};
    if (!batch)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return with_world(world, [&](auto& owner) { return owner.apply(*batch, *error); });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status KHAOZ_CALL khaoz_physics_step_prepare(khaoz_token world, float dt, uint32_t collision_steps,
                                                   uint64_t* pending) {
    if (!pending)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    *pending = 0;
    return with_world(world, [&](auto& owner) { return owner.prepare(dt, collision_steps, *pending); });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status KHAOZ_CALL khaoz_physics_publish(khaoz_token world, uint64_t pending, uint32_t accept,
                                              uint64_t* completed) {
    if (!completed || accept > 1)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    *completed = 0;
    return with_world(world, [&](auto& owner) { return owner.publish(pending, accept == 1, *completed); });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status KHAOZ_CALL khaoz_physics_read(khaoz_token world, uint64_t tick, uint32_t record_kind, void* dst,
                                           uint32_t cap, khaoz_counts* counts) {
    if (!counts)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    *counts = {};
    using khaoz::physics::RecordKind;
    const auto kind = record_kind <= UINT8_MAX ? RecordKind(record_kind) : RecordKind::unsupported;
    return with_world(world, [&](auto& owner) { return owner.read(tick, kind, dst, cap, *counts); });
}
