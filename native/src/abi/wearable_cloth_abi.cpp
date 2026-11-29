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

// World and cloth tokens occupy fixed ABI slots. NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_cloth_correct(khaoz_token world, khaoz_token cloth, uint64_t generation,
                                            const khaoz_vec3* positions, uint32_t count) {
    if (positions == nullptr || count == 0 || count > 4096)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::with_world<std::unique_lock<std::shared_mutex>>(
        world, [&](auto& value) { return value.correct_cloth(cloth, std::span(positions, count), generation); });
}

// World and support tokens occupy fixed ABI slots. NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_cloth_remove_support(khaoz_token world, khaoz_token support) {
    return khaoz::abi::with_world<std::unique_lock<std::shared_mutex>>(
        world, [&](auto& value) { return value.remove_cloth_support(support); });
}

// World, cloth and generation occupy fixed ABI slots. NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_cloth_correct_contacts(khaoz_token world, khaoz_token cloth, uint64_t generation,
                                                     const khaoz_vec3* positions,
                                                     const khaoz_cloth_face_response* response, uint32_t count) {
    if (!positions || !response || count == 0 || count > 4096)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::with_world<std::unique_lock<std::shared_mutex>>(world, [&](auto& value) {
        return value.correct_cloth(cloth, std::span(positions, count), generation, std::span(response, count));
    });
}

// World, cloth and generation occupy fixed ABI slots. NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_cloth_reject_tick(khaoz_token world, khaoz_token cloth, uint64_t generation) {
    return khaoz::abi::with_world<std::unique_lock<std::shared_mutex>>(
        world, [&](auto& value) { return value.reject_cloth_tick(cloth, generation); });
}
