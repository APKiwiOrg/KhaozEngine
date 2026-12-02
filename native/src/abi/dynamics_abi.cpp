#include "world_access.hpp"

using khaoz::abi::with_world;

khaoz_status KHAOZ_CALL khaoz_physics_install_dynamic(khaoz_token world, const khaoz_shape_desc* shape,
                                                      const khaoz_body_install* body, const khaoz_rigid_motion* motion,
                                                      khaoz_installed_shape* output, khaoz_operation_error* error) {
    if (!error)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    *error = {0, 0, UINT32_MAX, KHAOZ_SHAPE_REFUSAL_NONE};
    if (!shape || !body || !motion || !output || body->mobility == KHAOZ_MOBILITY_STATIC)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return with_world<std::unique_lock<std::shared_mutex>>(
        world, [&](auto& owner) { return owner.install_shape(*shape, *body, *output, *error, motion); });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status KHAOZ_CALL khaoz_physics_read_dynamic(khaoz_token world, khaoz_token body, khaoz_body_record* output) {
    if (!output)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return with_world<std::shared_lock<std::shared_mutex>>(
        world, [&](auto& owner) { return owner.read_dynamic(body, *output); });
}

khaoz_status KHAOZ_CALL khaoz_physics_preview_rebase(khaoz_token world, khaoz_vec3 new_origin, khaoz_leaf_bounds* dst,
                                                     uint32_t cap, khaoz_counts* counts) {
    if (!counts)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    *counts = {};
    return with_world<std::shared_lock<std::shared_mutex>>(
        world, [&](auto& owner) { return owner.preview_rebase(new_origin, dst, cap, *counts); });
}

khaoz_status KHAOZ_CALL khaoz_physics_rebase(khaoz_token world, khaoz_vec3 new_origin) {
    return with_world<std::unique_lock<std::shared_mutex>>(world,
                                                           [&](auto& owner) { return owner.rebase(new_origin); });
}

khaoz_status KHAOZ_CALL khaoz_physics_rebase_readback(khaoz_token world, khaoz_vec3 new_origin,
                                                      khaoz_body_record* bodies, uint32_t body_capacity,
                                                      khaoz_contact_record* contacts, uint32_t contact_capacity) {
    if ((!bodies && body_capacity != 0) || (!contacts && contact_capacity != 0))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const khaoz::physics::RebaseReadback readback{{bodies, body_capacity}, {contacts, contact_capacity}};
    return with_world<std::unique_lock<std::shared_mutex>>(
        world, [&](auto& owner) { return owner.rebase(new_origin, &readback); });
}
