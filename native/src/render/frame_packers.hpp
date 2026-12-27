#pragma once

#include "ambient_occlusion_images.hpp"
#include "beam_images.hpp"
#include "billboard_images.hpp"
#include "environment_images.hpp"
#include "foliage_images.hpp"
#include "ground_decal_images.hpp"
#include "interior_cut_image.hpp"
#include "khaoz/khaoz_render.h"
#include "lighting_clusters.hpp"
#include "outline_images.hpp"
#include "overlay_mesh_images.hpp"
#include "particle_images.hpp"
#include "point_light_images.hpp"
#include "post_filter_images.hpp"
#include "rigid_image.hpp"
#include "rigid_material_image.hpp"
#include "screen_effect_images.hpp"
#include "shadow_cast_kind.hpp"
#include "silhouette_images.hpp"
#include "skinned_packer.hpp"
#include "temporal_resolve_images.hpp"
#include "temporal_state.hpp"
#include "textured_billboard_images.hpp"
#include "trail_images.hpp"
#include "water_caustic_images.hpp"
#include "water_images.hpp"

#include <array>
#include <cstddef>
#include <span>
#include <vector>

namespace khaoz::render {

struct mesh_material_lookup {
    const void* context{};
    rigid_material_image (*resolve)(const void*, khaoz_render_resource_token) noexcept {};

    rigid_material_image operator()(uint64_t mesh_key) const noexcept {
        return resolve == nullptr ? rigid_material_image{} : resolve(context, mesh_key);
    }
};

struct rigid_run {
    uint64_t mesh_key{};
    uint32_t start{};
    uint32_t count{};
    uint32_t cut_count{};
};

struct rigid_shadow_source {
    std::array<float, 16> transform;
    std::array<int64_t, 3> anchor;
    float dissolve;
    shadow_cast_kind kind;
    bool complement;
    bool cut;
    bool anchored;
    bool moving;

    [[nodiscard]] bool casts() const noexcept { return kind != shadow_cast_kind::none; }
};

class packed_rigid_instances {
  public:
    void reserve(uint32_t count);
    void pack(std::span<const std::byte> records, const khaoz_render_frame_view& view, mesh_material_lookup lookup,
              bool collect_shadows = false, bool collect_motion = false);

    std::vector<rigid_run> runs;
    std::vector<rigid_material_image> materials;
    std::vector<rigid_image> images;
    std::vector<uint8_t> main_pass;
    std::vector<uint64_t> motion_keys;
    std::vector<rigid_shadow_source> shadow_sources;
    uint32_t culled_count{};
    uint32_t shadow_only_count{};

  private:
    std::vector<uint32_t> buckets_;
    std::vector<uint32_t> slots_;
    std::vector<std::array<uint32_t, 2>> cursors_;
};

struct packed_frame_images {
    std::array<float, 384> model{};
    point_light_images point_lights;
    lighting_clusters lighting;
    packed_rigid_instances rigid;
    packed_skins skins;
    motion_images motion;
    bool has_motion{};
    temporal_resolve_images temporal_resolve;
    post_filter_images filters;
    environment_images environment;
    distortion_images distortion;
    transition_image transition;
    ground_decal_images decals;
    ambient_occlusion_image ambient_occlusion;
    interior_cut_image interior;
    water_images water;
    water_caustic_images caustics;
    silhouette_images silhouettes;
    outline_images outlines;
    foliage_images foliage;
    std::array<float, 4> tone{};
    std::array<float, 16> edge{};
    std::array<float, 4> final{};
    std::array<float, 8> starfield{};
    std::array<float, 16> display_view_projection{};
    std::vector<khaoz_render_line_vertex> display_lines;
    std::vector<std::byte> display_fills;
    std::vector<std::byte> depth_lines;
    billboard_images billboards;
    beam_images beams;
    trail_images trails;
    overlay_mesh_images overlays;
    textured_billboard_images textured_billboards;
    particle_images particles;
    bool has_tone{};
    bool has_starfield{};

    void pack_uniforms(const khaoz_render_frame_view& view, const khaoz_render_post_settings& post,
                       khaoz_gpu_backend backend) noexcept;
    void pack_interior_cut(const khaoz_render_interior_cut& cut, interior_field_lookup fields) noexcept;
    // For a frame whose field was released after it was packed.
    void drop_interior_cut() noexcept;
    bool image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept;
    [[nodiscard]] const std::optional<unposable_skin>& unposable() const noexcept {
        return skins.unposable ? skins.unposable : outlines.poses.unposable;
    }
};

} // namespace khaoz::render
