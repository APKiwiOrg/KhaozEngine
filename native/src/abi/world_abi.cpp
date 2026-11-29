#include "world_access.hpp"

#include "khaoz_cost_database.hpp"
#include "physics/world/cost_probe.hpp"

#include <algorithm>
#include <string_view>

using khaoz::abi::with_world;

uint32_t KHAOZ_CALL khaoz_physics_cost_flags(void) {
    uint32_t flags = 0;
#if defined(JPH_CROSS_PLATFORM_DETERMINISTIC)
    flags |= KHAOZ_COST_DETERMINISTIC;
#endif
#if !defined(__FAST_MATH__) && !defined(_M_FP_FAST)
    flags |= KHAOZ_COST_PRECISE;
#endif
#if defined(JPH_CPU_X86)
    flags |= KHAOZ_COST_SSE2;
#elif defined(JPH_CPU_ARM)
    flags |= KHAOZ_COST_NEON;
#endif
#if defined(NDEBUG) && !defined(JPH_DEBUG) && !defined(_DEBUG)
    flags |= KHAOZ_COST_RELEASE;
#endif
#if KHAOZ_COST_PROBES
    flags |= KHAOZ_COST_INSTRUMENTED;
#endif
    return flags;
}

namespace {

uint32_t copy_cost_identity(std::string_view identity, uint8_t* destination, uint32_t capacity) {
    if (destination && capacity >= identity.size())
        std::copy(identity.begin(), identity.end(), destination);
    return uint32_t(identity.size());
}

} // namespace

uint32_t KHAOZ_CALL khaoz_physics_cost_source(uint8_t* dst, uint32_t cap) {
    return copy_cost_identity(KHAOZ_COST_CHECKOUT, dst, cap);
}

uint32_t KHAOZ_CALL khaoz_physics_cost_database(uint8_t* dst, uint32_t cap) {
    return copy_cost_identity(KHAOZ_COST_DATABASE, dst, cap);
}

khaoz_status KHAOZ_CALL khaoz_physics_cost_begin(uint32_t timed) {
    return timed <= 1 && khaoz::physics::begin_cost_observation(timed != 0) ? KHAOZ_OK : KHAOZ_ERROR_INVALID_ARGUMENT;
}

khaoz_status KHAOZ_CALL khaoz_physics_cost_end(uint64_t* values, uint32_t cap) {
    if (!values || cap < KHAOZ_COST_COUNT)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::physics::end_cost_observation(values) ? KHAOZ_OK : KHAOZ_ERROR_INVALID_ARGUMENT;
}

void KHAOZ_CALL khaoz_physics_cost_cloth_observer(khaoz_cloth_cost_observer observer) {
    khaoz::physics::set_cloth_cost_observer(observer);
}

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
    return with_world<std::unique_lock<std::shared_mutex>>(world,
                                                           [&](auto& owner) { return owner.apply(*batch, *error); });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status KHAOZ_CALL khaoz_physics_step_prepare(khaoz_token world, float dt, uint32_t collision_steps,
                                                   uint64_t* pending) {
    if (!pending)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    *pending = 0;
    return with_world<std::unique_lock<std::shared_mutex>>(
        world, [&](auto& owner) { return owner.prepare(dt, collision_steps, *pending); });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status KHAOZ_CALL khaoz_physics_publish(khaoz_token world, uint64_t pending, uint32_t accept,
                                              uint64_t* completed) {
    const khaoz::physics::CostPhaseScope cost(khaoz::physics::CostPhase::publish);
    if (!completed || accept > 1)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    *completed = 0;
    return with_world<std::unique_lock<std::shared_mutex>>(
        world, [&](auto& owner) { return owner.publish(pending, accept == 1, *completed); });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status KHAOZ_CALL khaoz_physics_read(khaoz_token world, uint64_t tick, uint32_t record_kind, void* dst,
                                           uint32_t cap, khaoz_counts* counts) {
    const khaoz::physics::CostPhaseScope cost(khaoz::physics::CostPhase::copy);
    if (!counts)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    *counts = {};
    using khaoz::physics::RecordKind;
    const auto kind = record_kind <= UINT8_MAX ? RecordKind(record_kind) : RecordKind::unsupported;
    return with_world<std::shared_lock<std::shared_mutex>>(
        world, [&](auto& owner) { return owner.read(tick, kind, dst, cap, *counts); });
}
