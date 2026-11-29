#include "khaoz/khaoz_cloth.h"

#include "world_access.hpp"

khaoz_status KHAOZ_CALL khaoz_cloth_bind(khaoz_token world, const khaoz_cloth_bind_desc* desc, khaoz_token* cloth) {
    if (cloth)
        *cloth = 0;
    if (!desc || !cloth)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::with_world<std::unique_lock<std::shared_mutex>>(
        world, [&](auto& value) { return value.bind_cloth(*desc, *cloth); });
}

// World and cloth tokens occupy fixed ABI slots. NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_cloth_pose(khaoz_token world, khaoz_token cloth, const khaoz_cloth_pose_batch* pose) {
    if (!pose)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::with_world<std::unique_lock<std::shared_mutex>>(
        world, [&](auto& value) { return value.pose_cloth(cloth, *pose); });
}

// World and cloth tokens occupy fixed ABI slots. NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_cloth_read(khaoz_token world, khaoz_token cloth, uint64_t generation,
                                         khaoz_cloth_vertex* dst, uint32_t cap, khaoz_counts* counts) {
    if (!counts)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    *counts = {};
    return khaoz::abi::with_world<std::shared_lock<std::shared_mutex>>(
        world, [&](auto& value) { return value.read_cloth(cloth, dst, generation, *counts, cap); });
}

// World and cloth tokens occupy fixed ABI slots. NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_cloth_reset(khaoz_token world, khaoz_token cloth, const khaoz_cloth_reset_desc* desc) {
    if (!desc)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::with_world<std::unique_lock<std::shared_mutex>>(
        world, [&](auto& value) { return value.reset_cloth(cloth, *desc); });
}

// World and cloth tokens occupy fixed ABI slots. NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_cloth_release(khaoz_token world, khaoz_token cloth) {
    return khaoz::abi::with_world<std::unique_lock<std::shared_mutex>>(
        world, [&](auto& value) { return value.release_cloth(cloth); });
}
