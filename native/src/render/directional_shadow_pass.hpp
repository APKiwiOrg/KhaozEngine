#pragma once

#include "directional_cascade_images.hpp"
#include "directional_shadow_casters.hpp"
#include "recording_pass.hpp"

namespace khaoz::render {

struct p1_frame_upload;

inline constexpr std::array directional_shadow_target{recording_target{std::string_view{"shadow.directional"}}};

bool has_directional_shadow(const khaoz_render_shadow_settings& settings) noexcept;
bool valid_shadow_layout(const khaoz_render_shadow_layout& layout) noexcept;

class directional_shadow_pass final : public recording_pass {
  public:
    explicit directional_shadow_pass(const p1_frame_upload& buffers)
        : recording_pass(recording_slot::before_opaque), buffers_(buffers) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(pass_context& context) override;
    void publish() noexcept override;
    void abandon() noexcept override;
    void configure(renderer_state& renderer, const khaoz_render_shadow_layout& layout);

    [[nodiscard]] const cascade_receiver_tail& receivers() const noexcept { return receivers_; }

  private:
    using set_owner = gfx::owned_handle<gfx::object_kind::resource_set>;

    struct atlas {
        atlas(gfx::device gpu, uint32_t tile_resolution, uint32_t column_count);
        void abandon() noexcept;

        uint32_t resolution;
        uint32_t count;
        gfx::owned_handle<gfx::object_kind::texture> color;
        gfx::owned_handle<gfx::object_kind::texture> depth;
        gfx::owned_handle<gfx::object_kind::framebuffer> framebuffer;
    };

    struct depth_route {
        void ensure(pass_context& context, gfx::buffer_handle uniforms, bool alpha_masked);
        void abandon() noexcept;

        gfx::owned_handle<gfx::object_kind::resource_layout> layout;
        const frame_pipeline* pipeline{};
        set_owner cascade_set;
    };

    void prepare_depth(pass_context& context, const cascade_fits& fits, const khaoz_render_shadow_settings& settings);
    void prepare_cutout_sets(pass_context& context, uint32_t cascade_count);
    void draw_cascade(pass_context& context, uint32_t cascade);

    const p1_frame_upload& buffers_;
    std::unique_ptr<atlas> atlas_;
    gfx::owned_handle<gfx::object_kind::sampler> sampler_;
    gfx::owned_handle<gfx::object_kind::buffer> uniforms_;
    depth_route opaque_;
    depth_route cutout_;
    set_owner interior_;
    std::map<uint64_t, set_owner> cutout_sets_;
    std::optional<cascade_light_basis> held_light_;
    std::optional<cascade_light_basis> pending_light_;
    cascade_fits previous_{};
    cascade_fits pending_{};
    directional_shadow_casters casters_;
    uint32_t candidates_{};
    bool atlas_rendered_{};
    cascade_receiver_tail receivers_{};
    cascade_depth_image depth_image_{};
    cascade_depth_image pending_depth_image_{};
    khaoz_render_shadow_diagnostics diagnostics_{};
};

} // namespace khaoz::render
