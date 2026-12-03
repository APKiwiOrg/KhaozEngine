#include "world_access.hpp"

using khaoz::abi::with_world;

khaoz_status KHAOZ_CALL khaoz_physics_install_shape(khaoz_token world, const khaoz_shape_desc* shape,
                                                    const khaoz_body_install* body, khaoz_installed_shape* output,
                                                    khaoz_operation_error* error) {
    if (!error)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    *error = {0, 0, UINT32_MAX, KHAOZ_SHAPE_REFUSAL_NONE};
    if (!shape || !body || !output || body->mobility != KHAOZ_MOBILITY_STATIC)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return with_world<std::unique_lock<std::shared_mutex>>(
        world, [&](auto& owner) { return owner.install_shape(*shape, *body, *output, *error); });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status KHAOZ_CALL khaoz_physics_shape_geometry(khaoz_token world, khaoz_token shape, uint32_t record_kind,
                                                     void* dst, uint32_t cap, khaoz_counts* counts) {
    if (!counts)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    *counts = {};
    using khaoz::physics::GeometryRecordKind;
    const auto kind = record_kind <= UINT8_MAX ? GeometryRecordKind(record_kind) : GeometryRecordKind::unsupported;
    return with_world<std::shared_lock<std::shared_mutex>>(
        world, [&](auto& owner) { return owner.shape_geometry(shape, kind, dst, cap, *counts); });
}

khaoz_status KHAOZ_CALL khaoz_physics_query(khaoz_token world, const khaoz_selection* selection,
                                            const khaoz_query* requests, uint32_t count, khaoz_query_result* results,
                                            uint32_t cap, khaoz_counts* counts) {
    if (!counts)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    *counts = {};
    if (!selection || (count != 0 && !requests))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return with_world<std::shared_lock<std::shared_mutex>>(
        world, [&](auto& owner) { return owner.query(*selection, {requests, count}, results, cap, *counts); });
}
