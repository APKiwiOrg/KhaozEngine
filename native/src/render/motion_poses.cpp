#include "motion_poses.hpp"

#include <cstring>

namespace khaoz::render {
namespace {

// Visits the rows whose keys the next frame may read. Eligibility was fixed when each draw was submitted.
template <class Row, class Visitor> void each_eligible(std::span<const std::byte> rows, Visitor visit) {
    constexpr uint32_t unread = KHAOZ_RENDER_RIGID_SHADOW_ONLY | KHAOZ_RENDER_RIGID_SKIP_MOTION_WRITE;
    for (; !rows.empty(); rows = rows.subspan(sizeof(Row))) {
        Row row{};
        std::memcpy(&row, rows.data(), sizeof(Row));
        if (row.motion_key != 0 && (row.flags & unread) == 0)
            visit(row);
    }
}

} // namespace

uint32_t rigid_poses::reserve(std::span<const std::byte> rows) {
    uint32_t count = 0;
    each_eligible<khaoz_render_rigid_instance>(rows, [&](const auto&) { ++count; });
    poses_.reserve(count);
    return count;
}

void rigid_poses::collect(std::span<const std::byte> rows, uint32_t count) noexcept {
    poses_.clear(count);
    if (count == 0)
        return;
    each_eligible<khaoz_render_rigid_instance>(rows, [&](const auto& row) {
        rigid_pose pose{.world = {},
                        .anchor = {row.anchor_x, row.anchor_y, row.anchor_z},
                        .anchored = (row.flags & KHAOZ_RENDER_RIGID_ANCHORED) != 0};
        std::ranges::copy(row.transform, pose.world.begin());
        poses_.record(row.motion_key, pose);
    });
}

uint32_t skin_poses::reserve(const skin_rows& submitted) {
    uint32_t count = 0;
    std::size_t bones = 0;
    each_eligible<khaoz_render_skinned_instance>(submitted.rows, [&](const auto& row) {
        ++count;
        bones += row.bone_count;
    });
    poses_.reserve(count);
    if (bones > bones_.size())
        bones_.resize(bones);
    return count;
}

void skin_poses::collect(const skin_rows& submitted, uint32_t count) noexcept {
    poses_.clear(count);
    if (count == 0)
        return;
    uint32_t next = 0;
    each_eligible<khaoz_render_skinned_instance>(submitted.rows, [&](const auto& row) {
        skin_pose pose{.world = {}, .first_bone = next, .bone_count = row.bone_count};
        std::ranges::copy(row.transform, pose.world.begin());
        poses_.record(row.motion_key, pose);
        const auto source = submitted.bones.subspan(row.first_bone * sizeof(khaoz_render_bone_matrix),
                                                    row.bone_count * sizeof(khaoz_render_bone_matrix));
        std::ranges::copy(source, std::as_writable_bytes(std::span{bones_}.subspan(next, row.bone_count)).begin());
        next += row.bone_count;
    });
}

} // namespace khaoz::render
