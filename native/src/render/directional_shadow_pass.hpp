#pragma once

#include "cascade_foliage.hpp"
#include "cascade_skins.hpp"
#include "directional_shadow_casters.hpp"
#include "recording_pass.hpp"

#include <cstdint>
#include <map>

namespace khaoz::render {

class interior_cut_pass;
struct p1_frame_upload;

inline constexpr std::array directional_shadow_target{recording_target{std::string_view{"shadow.directional"}}};

bool has_directional_shadow(const khaoz_render_shadow_settings& settings) noexcept;
bool valid_shadow_layout(const khaoz_render_shadow_layout& layout) noexcept;

class directional_shadow_pass final : public recording_pass {
  public:
    directional_shadow_pass(const p1_frame_upload& buffers, const skin_uploads& skins,
                            const interior_cut_pass& interiors, const foliage_upload& foliage)
        : recording_pass(recording_slot::before_opaque, timing_group::shadow_depth), buffers_(buffers),
          interiors_(interiors), skins_(skins), foliage_(foliage) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void bind_shared_rows(pass_context& context) override;
    void record(record_context& context) override;
    void publish() noexcept override;
    void discard() noexcept override;
    void abandon() noexcept override;
    void configure(renderer_state& renderer, const khaoz_render_shadow_layout& layout);
    // The cascades the next record of this packet fits, without moving the held light.
    [[nodiscard]] cascade_fits fits_for(const frame_packet& packet) const;

    // The atlas once a record has drawn it, otherwise no texture.
    [[nodiscard]] recorded_lut rendered_atlas() const noexcept;
    [[nodiscard]] const cascade_receiver_tail& receivers() const noexcept { return receivers_; }

  private:
    struct atlas {
        atlas(gfx::device gpu, uint32_t tile_resolution, uint32_t column_count);
        void abandon() noexcept;

        uint32_t resolution;
        uint32_t count;
        gfx::owned_handle<gfx::object_kind::texture> color;
        gfx::owned_handle<gfx::object_kind::texture> depth;
        gfx::owned_handle<gfx::object_kind::framebuffer> framebuffer;
    };

    [[nodiscard]] khaoz_render_shadow_settings with_live_layout(khaoz_render_shadow_settings settings) const noexcept;
    void prepare_depth(pass_context& context, const cascade_fits& fits, const khaoz_render_shadow_settings& settings);
    void prepare_routes(pass_context& context, uint32_t cascade_count);
    void scissor_to(const gfx::recorder& commands, uint32_t cascade) const;
    void draw_cascade(pass_context& context, uint32_t cascade);

    const p1_frame_upload& buffers_;
    const interior_cut_pass& interiors_;
    std::unique_ptr<atlas> atlas_;
    gfx::owned_handle<gfx::object_kind::sampler> sampler_;
    gfx::owned_handle<gfx::object_kind::buffer> uniforms_;
    cascade_depth_routes routes_;
    cascade_skins skins_;
    cascade_foliage foliage_;
    std::map<std::size_t, gfx::owned_handle<gfx::object_kind::resource_set>> cutouts_;
    std::optional<cascade_light_basis> held_light_;
    std::optional<cascade_light_basis> pending_light_;
    cascade_fits previous_{};
    cascade_fits pending_{};
    directional_shadow_casters casters_;
    uint64_t interior_version_{};
    uint32_t candidates_{};
    bool atlas_rendered_{};
    bool holds_skins_{};
    cascade_receiver_tail receivers_{};
    cascade_depth_image depth_image_{};
    cascade_depth_image pending_depth_image_{};
    khaoz_render_shadow_diagnostics diagnostics_{};
};

} // namespace khaoz::render
