#pragma once

#include "buffer_limits.hpp"
#include "frame_packet.hpp"

#include <array>
#include <cstring>
#include <limits>
#include <type_traits>

namespace khaoz::render {

struct packet_block_access {
    void (*read)(frame_packet&, std::span<const std::byte>) noexcept;
    std::span<const std::byte> (*bytes)(const frame_packet&) noexcept;
};

struct frame_packet_block {
    khaoz_render_block_kind kind;
    uint32_t stride;
    packet_block_access payload;
    uint32_t alignment{KHAOZ_RENDER_PACKET_ALIGNMENT};
    uint32_t min_count{1};
    uint32_t max_count{1};
    uint32_t count_multiple{1};
    bool required{};
};

template <auto Member> constexpr packet_block_access packet_member() {
    return {
        [](frame_packet& frame, std::span<const std::byte> bytes) noexcept {
            auto& record = frame.*Member;
            if constexpr (std::is_same_v<std::remove_cvref_t<decltype(record)>, std::span<const std::byte>>)
                record = bytes;
            else
                std::memcpy(&record, bytes.data(), sizeof(record));
        },
        [](const frame_packet& frame) noexcept {
            const auto& record = frame.*Member;
            if constexpr (std::is_same_v<std::remove_cvref_t<decltype(record)>, std::span<const std::byte>>)
                return record;
            else
                return std::span<const std::byte>{std::as_bytes(std::span{&record, 1})};
        },
    };
}

inline constexpr std::array frame_packet_blocks{
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_FRAME_VIEW,
                       .stride = sizeof(khaoz_render_frame_view),
                       .payload = packet_member<&frame_packet::view>(),
                       .required = true},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_RIGID_INSTANCES,
                       .stride = sizeof(khaoz_render_rigid_instance),
                       .payload = packet_member<&frame_packet::rigid>(),
                       .min_count = 0,
                       .max_count = std::numeric_limits<uint32_t>::max()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_POST_SETTINGS,
                       .stride = sizeof(khaoz_render_post_settings),
                       .payload = packet_member<&frame_packet::post>()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_QUALITY_SETTINGS,
                       .stride = sizeof(khaoz_render_quality_settings),
                       .payload = packet_member<&frame_packet::quality>()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_DEBUG_SETTINGS,
                       .stride = sizeof(khaoz_render_debug_settings),
                       .payload = packet_member<&frame_packet::debug>()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_TEMPORAL_SETTINGS,
                       .stride = sizeof(khaoz_render_temporal_settings),
                       .payload = packet_member<&frame_packet::temporal>()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_TEMPORAL_RESOLVE_SETTINGS,
                       .stride = sizeof(khaoz_render_temporal_resolve_settings),
                       .payload = packet_member<&frame_packet::temporal_resolve>()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_PREVIOUS_RIGID,
                       .stride = sizeof(khaoz_render_rigid_instance),
                       .payload = packet_member<&frame_packet::previous_rigid>(),
                       .max_count = UINT32_MAX},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_SHADOW_SETTINGS,
                       .stride = sizeof(khaoz_render_shadow_settings),
                       .payload = packet_member<&frame_packet::shadow>()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_SHADOW_CAPTURE,
                       .stride = sizeof(khaoz_render_shadow_capture),
                       .payload = packet_member<&frame_packet::shadow_capture>()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_REQUIRED_FEATURES,
                       .stride = sizeof(khaoz_render_required_features),
                       .payload = packet_member<&frame_packet::required_features>()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_DISPLAY_LINES,
                       .stride = sizeof(khaoz_render_line_vertex),
                       .payload = packet_member<&frame_packet::lines>(),
                       .min_count = 0,
                       .max_count = std::numeric_limits<uint32_t>::max(),
                       .count_multiple = 2},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_POINT_LIGHTS,
                       .stride = sizeof(khaoz_render_point_light),
                       .payload = packet_member<&frame_packet::point_lights>(),
                       .max_count = maximum_point_lights},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_PALETTE,
                       .stride = sizeof(khaoz_render_palette_entry),
                       .payload = packet_member<&frame_packet::palette>(),
                       .max_count = KHAOZ_RENDER_MAX_PALETTE_ENTRIES},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_POINT_CLUSTER_VIEW,
                       .stride = sizeof(khaoz_render_point_cluster_view),
                       .payload = packet_member<&frame_packet::point_cluster_view>()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_POINT_SHADOW_SETTINGS,
                       .stride = sizeof(khaoz_render_point_shadow_settings),
                       .payload = packet_member<&frame_packet::point_shadow>()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_ENVIRONMENT_SETTINGS,
                       .stride = sizeof(khaoz_render_environment_settings),
                       .payload = packet_member<&frame_packet::environment>()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_DISTORTION_SPRITES,
                       .stride = sizeof(khaoz_render_distortion_sprite),
                       .payload = packet_member<&frame_packet::distortion_sprites>(),
                       .max_count = std::numeric_limits<uint32_t>::max()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_DISTORTION_SETTINGS,
                       .stride = sizeof(khaoz_render_distortion_settings),
                       .payload = packet_member<&frame_packet::distortion>()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_TRANSITION_SETTINGS,
                       .stride = sizeof(khaoz_render_transition_settings),
                       .payload = packet_member<&frame_packet::transition>()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_SHADOW_BLOBS,
                       .stride = sizeof(khaoz_render_shadow_blob),
                       .payload = packet_member<&frame_packet::shadow_blobs>(),
                       .max_count = std::numeric_limits<uint32_t>::max()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_GROUND_DECALS,
                       .stride = sizeof(khaoz_render_ground_decal),
                       .payload = packet_member<&frame_packet::ground_decals>(),
                       .max_count = std::numeric_limits<uint32_t>::max()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_DECAL_SETTINGS,
                       .stride = sizeof(khaoz_render_decal_settings),
                       .payload = packet_member<&frame_packet::decal_settings>()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_AMBIENT_OCCLUSION,
                       .stride = sizeof(khaoz_render_ambient_occlusion),
                       .payload = packet_member<&frame_packet::ambient_occlusion>()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_SKINNED_INSTANCES,
                       .stride = sizeof(khaoz_render_skinned_instance),
                       .payload = packet_member<&frame_packet::skins>(),
                       .max_count = std::numeric_limits<uint32_t>::max()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_BONE_PALETTE,
                       .stride = sizeof(khaoz_render_bone_matrix),
                       .payload = packet_member<&frame_packet::bone_palette>(),
                       .max_count = std::numeric_limits<uint32_t>::max()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_SKINNING_SETTINGS,
                       .stride = sizeof(khaoz_render_skinning_settings),
                       .payload = packet_member<&frame_packet::skinning>()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_WATER_SETTINGS,
                       .stride = sizeof(khaoz_render_water_settings),
                       .payload = packet_member<&frame_packet::water>()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_WATER_LOOKS,
                       .stride = sizeof(khaoz_render_water_look),
                       .payload = packet_member<&frame_packet::water_looks>(),
                       .max_count = std::numeric_limits<uint32_t>::max()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_WATER_PLANES,
                       .stride = sizeof(khaoz_render_water_plane),
                       .payload = packet_member<&frame_packet::water_planes>(),
                       .max_count = std::numeric_limits<uint32_t>::max() / KHAOZ_RENDER_WATER_PLANE_SLOT_BYTES},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_WATER_FOCUS_AXES,
                       .stride = sizeof(khaoz_render_water_focus_axes),
                       .payload = packet_member<&frame_packet::water_focus_axes>(),
                       .max_count = std::numeric_limits<uint32_t>::max() / KHAOZ_RENDER_WATER_GRID_SLICE_BYTES},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_PREVIOUS_SKINS,
                       .stride = sizeof(khaoz_render_skinned_instance),
                       .payload = packet_member<&frame_packet::previous_skins>(),
                       .max_count = std::numeric_limits<uint32_t>::max()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_PREVIOUS_BONES,
                       .stride = sizeof(khaoz_render_bone_matrix),
                       .payload = packet_member<&frame_packet::previous_bones>(),
                       .max_count = std::numeric_limits<uint32_t>::max()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_WATER_BATHYMETRY,
                       .stride = sizeof(khaoz_render_water_bathymetry),
                       .payload = packet_member<&frame_packet::water_bathymetry>()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_WATER_OPTICS,
                       .stride = sizeof(khaoz_render_water_optics),
                       .payload = packet_member<&frame_packet::water_optics>(),
                       .max_count = std::numeric_limits<uint32_t>::max()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_WATER_CAUSTIC_VIEW,
                       .stride = sizeof(khaoz_render_water_caustic_view),
                       .payload = packet_member<&frame_packet::water_caustic_view>()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_SILHOUETTES,
                       .stride = sizeof(khaoz_render_silhouette),
                       .payload = packet_member<&frame_packet::silhouettes>(),
                       .max_count = static_cast<uint32_t>(most_items(sizeof(silhouette_slot)))},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_OUTLINE_GROUPS,
                       .stride = sizeof(khaoz_render_outline_group),
                       .payload = packet_member<&frame_packet::outline_groups>(),
                       .max_count = std::numeric_limits<uint32_t>::max()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_OUTLINE_PARTS,
                       .stride = sizeof(khaoz_render_outline_part),
                       .payload = packet_member<&frame_packet::outline_parts>(),
                       .max_count = std::numeric_limits<uint32_t>::max()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_DISPLAY_FILLS,
                       .stride = sizeof(khaoz_render_line_vertex),
                       .payload = packet_member<&frame_packet::fills>(),
                       .max_count = std::numeric_limits<uint32_t>::max(),
                       .count_multiple = 3},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_DEPTH_LINES,
                       .stride = sizeof(khaoz_render_line_vertex),
                       .payload = packet_member<&frame_packet::depth_lines>(),
                       .max_count = std::numeric_limits<uint32_t>::max(),
                       .count_multiple = 2},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_EFFECT_SETTINGS,
                       .stride = sizeof(khaoz_render_effect_settings),
                       .payload = packet_member<&frame_packet::effect_settings>()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_DISPLAY_BILLBOARDS,
                       .stride = sizeof(khaoz_render_display_billboard),
                       .payload = packet_member<&frame_packet::display_billboards>(),
                       .max_count = static_cast<uint32_t>(most_items(6 * sizeof(billboard_vertex)))},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_BEAMS,
                       .stride = sizeof(khaoz_render_beam),
                       .payload = packet_member<&frame_packet::beams>(),
                       .max_count = static_cast<uint32_t>(most_items(6 * sizeof(beam_vertex)))},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_TRAIL_STYLES,
                       .stride = sizeof(khaoz_render_trail_style),
                       .payload = packet_member<&frame_packet::trail_styles>(),
                       .max_count = static_cast<uint32_t>(most_items(6 * sizeof(trail_vertex)))},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_TRAIL_SAMPLES,
                       .stride = sizeof(khaoz_render_trail_sample),
                       .payload = packet_member<&frame_packet::trail_samples>(),
                       .max_count = static_cast<uint32_t>(most_items(sizeof(khaoz_render_trail_sample)))},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_OVERLAY_MESHES,
                       .stride = sizeof(khaoz_render_overlay_mesh),
                       .payload = packet_member<&frame_packet::overlay_meshes>(),
                       .max_count = static_cast<uint32_t>(most_items(sizeof(overlay_mesh_slot)))},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_OUTLINE_BONES,
                       .stride = sizeof(khaoz_render_bone_matrix),
                       .payload = packet_member<&frame_packet::outline_bones>(),
                       .max_count = std::numeric_limits<uint32_t>::max()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_WATER_SURFACES,
                       .stride = sizeof(khaoz_render_water_surface),
                       .payload = packet_member<&frame_packet::water_surfaces>(),
                       .max_count = std::numeric_limits<uint32_t>::max() / KHAOZ_RENDER_WATER_PLANE_SLOT_BYTES},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_INTERIOR_CUT,
                       .stride = sizeof(khaoz_render_interior_cut),
                       .payload = packet_member<&frame_packet::interior_cut>()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_FOLIAGE_UNIFORMS,
                       .stride = sizeof(khaoz_render_foliage_uniforms),
                       .payload = packet_member<&frame_packet::foliage_uniforms>(),
                       .max_count = static_cast<uint32_t>(most_items(sizeof(foliage_slot)))},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_FOLIAGE_DRAWS,
                       .stride = sizeof(khaoz_render_foliage_draw),
                       .payload = packet_member<&frame_packet::foliage_draws>(),
                       .max_count = std::numeric_limits<uint32_t>::max()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_FOLIAGE_CASTERS,
                       .stride = sizeof(khaoz_render_foliage_draw),
                       .payload = packet_member<&frame_packet::foliage_casters>(),
                       .max_count = std::numeric_limits<uint32_t>::max()},
};

} // namespace khaoz::render
