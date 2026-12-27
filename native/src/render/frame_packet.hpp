#pragma once

#include "ambient_occlusion_fallback.hpp"
#include "foliage_batch_lookup.hpp"
#include "frame_packers.hpp"
#include "interior_field_lookup.hpp"
#include "outline_mesh_lookup.hpp"

#include <optional>

namespace khaoz::render {

struct prepared_frame {
    khaoz_render_frame_view view{};
    khaoz_render_post_settings post{};
    khaoz_render_quality_settings quality{};
    khaoz_render_shadow_settings shadow{};
    khaoz_render_shadow_capture shadow_capture{};
    khaoz_render_point_shadow_settings point_shadow{};
    khaoz_render_environment_settings environment{};
    khaoz_render_temporal_resolve_settings temporal_resolve{};
    khaoz_render_prepare_results results{};
    packed_frame_images images;
    temporal_frame temporal;
    ambient_occlusion_fallback without_ambient_occlusion;
    uint64_t required_features{};
    uint64_t newest_asset{}; // The number given last when the frame was packed.

    [[nodiscard]] frame_target_key target_key() const noexcept;
    uint32_t first_unported_feature(uint32_t max_color_attachments = KHAOZ_GPU_MAX_COLOR_ATTACHMENTS) const noexcept;
    void drop_ambient_occlusion() noexcept { without_ambient_occlusion.apply(*this); }
};

struct frame_packet {
    khaoz_render_frame_view view{};
    khaoz_render_post_settings post{};
    khaoz_render_quality_settings quality{};
    khaoz_render_shadow_settings shadow{};
    khaoz_render_shadow_capture shadow_capture{};
    khaoz_render_point_shadow_settings point_shadow{};
    khaoz_render_environment_settings environment{};
    khaoz_render_prepare_results results{};
    uint64_t required_features{};
    khaoz_render_debug_settings debug{};
    // The original packet omits the default Fine request when no temporal consumer is active.
    khaoz_render_temporal_settings temporal = [] {
        khaoz_render_temporal_settings defaults{};
        defaults.detail_fallback = 1;
        return defaults;
    }();
    khaoz_render_temporal_resolve_settings temporal_resolve{};
    std::span<const std::byte> previous_rigid;
    std::span<const std::byte> previous_skins;
    std::span<const std::byte> previous_bones;
    std::span<const std::byte> rigid;
    std::span<const std::byte> lines;
    std::span<const std::byte> fills;
    std::span<const std::byte> depth_lines;
    khaoz_render_effect_settings effect_settings{};
    std::span<const std::byte> particles;
    std::span<const std::byte> display_billboards;
    std::span<const std::byte> beams;
    std::span<const std::byte> trail_styles;
    std::span<const std::byte> trail_samples;
    std::span<const std::byte> overlay_meshes;
    std::span<const std::byte> textured_billboards;
    std::span<const std::byte> palette;
    std::span<const std::byte> point_lights;
    std::span<const std::byte> distortion_sprites;
    khaoz_render_distortion_settings distortion{};
    khaoz_render_transition_settings transition{};
    std::span<const std::byte> shadow_blobs;
    std::span<const std::byte> ground_decals;
    khaoz_render_decal_settings decal_settings{};
    khaoz_render_ambient_occlusion ambient_occlusion{};
    khaoz_render_point_cluster_view point_cluster_view{};
    std::span<const std::byte> skins;
    std::span<const std::byte> bone_palette;
    khaoz_render_skinning_settings skinning{};
    khaoz_render_water_settings water{};
    std::span<const std::byte> water_looks;
    std::span<const std::byte> water_planes;
    std::span<const std::byte> water_focus_axes;
    khaoz_render_water_bathymetry water_bathymetry{};
    std::span<const std::byte> water_optics;
    std::span<const std::byte> water_surfaces;
    khaoz_render_water_caustic_view water_caustic_view{};
    khaoz_render_interior_cut interior_cut{};
    std::span<const std::byte> silhouettes;
    std::span<const std::byte> outline_groups;
    std::span<const std::byte> outline_parts;
    std::span<const std::byte> outline_bones;
    std::span<const std::byte> foliage_uniforms;
    std::span<const std::byte> foliage_draws;
    std::span<const std::byte> foliage_casters;
    // The reader of the packet sets these before it packs a frame.
    water_field_lookup water_fields{};
    interior_field_lookup interior_fields{};
    outline_mesh_lookup outline_meshes{};
    foliage_batch_lookup foliage_batches{};
    // The layers the caustic atlases of the renderer hold already.
    uint32_t caustic_atlas_layers{};

    void pack(prepared_frame& frame, khaoz_gpu_backend backend, mesh_material_lookup lookup = {},
              const transition_history& previous = {}, const temporal_latch* last = nullptr,
              const skin_scene& skins = {}) const;
};

class prepared_frame_storage {
  public:
    void prepare(const frame_packet& packet, khaoz_gpu_backend backend, mesh_material_lookup lookup = {},
                 bool grade_resolved = false, const skin_scene& skins = {});
    void note_recorded() noexcept { note_recorded(live_.temporal.primary.diagnostics, false); }
    // A record can lower the validity and the detail its packet asked for. A repeat, later views and the next
    // frame follow the record.
    void note_recorded(const khaoz_render_temporal_diagnostics& recorded, bool ambient_occlusion_refused) noexcept;
    void drop_interior_cut() noexcept { live_.images.drop_interior_cut(); }
    [[nodiscard]] const prepared_frame& current() const noexcept { return live_; }

  private:
    prepared_frame live_;
    prepared_frame staging_;
    transition_history previous_;
    std::optional<int64_t> prepared_index_;
    std::optional<temporal_latch> last_;
    motion_submissions submissions_;
};

bool read_frame_packet(const void* packet, uint32_t size, frame_packet& frame, khaoz_render_refusal& refusal,
                       skinned_mesh_lookup skinned_meshes = {}, foliage_batch_lookup foliage = {}) noexcept;

} // namespace khaoz::render
