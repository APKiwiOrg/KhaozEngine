#include "outline_poses.hpp"

#include "frame_packet.hpp"

#include <algorithm>

namespace khaoz::render {
namespace {

constexpr khaoz_render_bone_matrix identity_bone{{1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1}};

outline_palette read_pose(const frame_packet& packet, const khaoz_render_outline_part& part) noexcept {
    constexpr auto bone_bytes = sizeof(khaoz_render_bone_matrix);
    outline_palette pose{};
    std::ranges::copy(packet.outline_bones.subspan(part.first_bone * bone_bytes, part.bone_count * bone_bytes),
                      std::as_writable_bytes(std::span{pose}).begin());
    std::ranges::fill(std::span{pose}.subspan(part.bone_count), identity_bone);
    return pose;
}

} // namespace

void outline_poses::begin() noexcept {
    palettes.clear();
    unposable.reset();
    vertex_count_ = 0;
}

outline_part outline_poses::add(const frame_packet& packet, const khaoz_render_outline_part& part,
                                const skinned_mesh_facts& mesh) {
    const auto pose = read_pose(packet, part);
    if (packet.skinning.cpu_skinning == 0) {
        palettes.push_back(pose);
        return {part.mesh_key, outline_geometry::posed, static_cast<uint32_t>(palettes.size()) - 1};
    }
    const outline_part deformed{part.mesh_key, outline_geometry::deformed, vertex_count_};
    if (const auto vertex = mesh.rest->first_unposable(); vertex && !unposable)
        unposable = unposable_skin{part.mesh_key, *vertex};
    if (unposable)
        return deformed;
    const auto count = static_cast<uint32_t>(mesh.rest->vertices().size());
    vertex_count_ += count;
    if (vertices.size() < vertex_count_)
        vertices.resize(vertex_count_);
    deform_skin(*mesh.rest, pose, packet.skinning.fused_transforms != 0,
                std::span{vertices}.subspan(deformed.pose, count));
    return deformed;
}

// The stream shrinks only here, so a warm one is written once and never cleared.
void outline_poses::finish() { vertices.resize(unposable ? 0 : vertex_count_); }

} // namespace khaoz::render
