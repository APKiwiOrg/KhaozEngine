#include "khaoz/khaoz_checkpoint.h"

#include "world_access.hpp"

namespace {
thread_local khaoz_checkpoint_failure_reason failure = KHAOZ_CHECKPOINT_NONE;
}

khaoz_status KHAOZ_CALL khaoz_physics_checkpoint_read(khaoz_token world, uint8_t* dst, uint32_t cap,
                                                      khaoz_counts* counts) {
    failure = KHAOZ_CHECKPOINT_NONE;
    if (!counts)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    *counts = {};
    return khaoz::abi::with_world<std::shared_lock<std::shared_mutex>>(
        world, [&](auto& owner) { return owner.read_checkpoint(dst, cap, *counts, failure); });
}

khaoz_status KHAOZ_CALL khaoz_physics_checkpoint_restore(const uint8_t* data, uint32_t len,
                                                         khaoz_token* restored_world) {
    failure = KHAOZ_CHECKPOINT_NONE;
    if (!restored_world)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    *restored_world = 0;
    if (!data && len != 0)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::guard(
        [&] { return khaoz::physics::World::restore_checkpoint({data, len}, *restored_world, failure); });
}

uint32_t KHAOZ_CALL khaoz_physics_checkpoint_failure(void) { return failure; }

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status KHAOZ_CALL khaoz_physics_checkpoint_rebind(khaoz_token world, khaoz_token source, khaoz_token* rebound) {
    failure = KHAOZ_CHECKPOINT_NONE;
    if (!rebound)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    *rebound = 0;
    return khaoz::abi::with_world<std::shared_lock<std::shared_mutex>>(
        world, [&](auto& owner) { return owner.rebind_checkpoint(source, *rebound, failure); });
}

khaoz_status KHAOZ_CALL khaoz_physics_checkpoint_validate_body(khaoz_token world,
                                                               const khaoz_checkpoint_body_binding* binding) {
    if (!binding)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::with_world<std::shared_lock<std::shared_mutex>>(
        world, [&](const auto& owner) { return owner.validate_checkpoint_body(*binding); });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The C ABI takes the world and its shape token.
khaoz_status KHAOZ_CALL khaoz_physics_checkpoint_shape(khaoz_token world, khaoz_token shape, uint32_t kind, void* dst,
                                                       uint32_t cap, khaoz_counts* counts) {
    if (!counts)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    *counts = {};
    if (kind < KHAOZ_CHECKPOINT_SHAPE_LEAF || kind > KHAOZ_CHECKPOINT_SHAPE_INDEX)
        return KHAOZ_ERROR_UNSUPPORTED;
    return khaoz::abi::with_world<std::shared_lock<std::shared_mutex>>(world, [&](const auto& owner) {
        return owner.checkpoint_shape(shape, static_cast<khaoz::physics::CheckpointShapeRecord>(kind), dst, cap,
                                      *counts);
    });
}

khaoz_status KHAOZ_CALL khaoz_physics_trace_settings(khaoz_token world, uint8_t* dst, uint32_t cap,
                                                     khaoz_counts* counts) {
    if (!counts)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    *counts = {};
    return khaoz::abi::with_world<std::shared_lock<std::shared_mutex>>(
        world, [&](auto& owner) { return owner.read_trace_settings(dst, cap, *counts); });
}
