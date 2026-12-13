#pragma once

#include "p1_recording_passes.hpp"

#include <array>
#include <optional>

namespace khaoz::render {

inline constexpr std::array atmosphere_sky_view_target{recording_target{std::string_view{"atmosphere.sky-view"}}};

class atmosphere_pass final : public recording_pass {
  public:
    atmosphere_pass() : recording_pass(recording_slot::frame_begin) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(pass_context& context) override;
    void publish() noexcept override;
    void abandon() noexcept override;

    [[nodiscard]] static bool is_lut_diagnostic(uint32_t kind) noexcept;
    khaoz_status copy_lut(gfx::device gpu, recorded_diagnostics_copy output, khaoz_render_refusal& refusal) const;

  private:
    struct lut_draw {
        const frame_pipeline* pipeline{};
        gfx::owned_handle<gfx::object_kind::framebuffer> framebuffer;
        gfx::owned_handle<gfx::object_kind::resource_set> bindings;

        void prepare(pass_context& context, std::string_view program, gfx::texture_handle texture,
                     std::span<const gfx::resource_binding> resources);
        void record(pass_context& context) const;
        void abandon() noexcept;
    };

    struct lut_resources {
        explicit lut_resources(pass_context& context);

        gfx::owned_handle<gfx::object_kind::texture> transmittance;
        gfx::owned_handle<gfx::object_kind::texture> multi_scattering;
        gfx::texture_handle sky_view;
        gfx::owned_handle<gfx::object_kind::sampler> clamp;
        lut_draw transmittance_draw;
        lut_draw multi_scattering_draw;
        lut_draw sky_view_draw;
    };

    using physical_key = std::array<float, 16>;

    std::optional<lut_resources> resources_;
    std::optional<physical_key> physical_;
    physical_key next_physical_{};
    khaoz_render_atmosphere_counts counts_{};
    khaoz_render_atmosphere_counts next_counts_{};
    bool enabled_{};
    bool next_enabled_{};
};

class sky_background_pass final : public recording_pass {
  public:
    sky_background_pass() : recording_pass(recording_slot::after_opaque) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(pass_context& context) override;
    void abandon() noexcept override { uniform_.abandon(); }

  private:
    pass_uniform<sizeof(sky_uniform)> uniform_;
    const frame_pipeline* pipeline_{};
    gfx::framebuffer_handle framebuffer_;
    gfx::set_handle bindings_;
};

} // namespace khaoz::render
