#pragma once

#include "program_table.hpp"
#include "rigid_binding_table.hpp"

#include <array>

namespace khaoz::render {

struct rigid_atmosphere_resources {
    gfx::buffer_handle uniform;
    gfx::texture_handle sky_view;
    gfx::sampler_handle sampler;

    static constexpr gfx::texture_desc sky_view_desc{192, 108, gfx::pixel_format::rgba16_float,
                                                     gfx::texture_usage::render_target | gfx::texture_usage::sampled};
};

class rigid_resources {
  public:
    static constexpr uint32_t frame_uniform_bytes = 1536;
    static constexpr uint32_t binding_count = static_cast<uint32_t>(rigid_binding_owners.size());

    rigid_resources(gfx::device gpu, resource_registry& resources);
    void initialize();
    [[nodiscard]] rigid_binding_table& bindings() noexcept { return bindings_; }
    [[nodiscard]] gfx::layout_handle layout() const;
    [[nodiscard]] gfx::layout_handle layout(const program_table& programs);
    [[nodiscard]] std::span<const gfx::layout_element> layout_elements() const noexcept { return elements_; }
    [[nodiscard]] gfx::buffer_handle frame_uniform() const;
    [[nodiscard]] gfx::buffer_handle initial_point_lights() const;
    [[nodiscard]] gfx::buffer_handle point_clusters() const;
    [[nodiscard]] gfx::sampler_handle point_sampler() const;
    [[nodiscard]] gfx::sampler_handle linear_sampler() const;
    [[nodiscard]] rigid_atmosphere_resources atmosphere() const;
    [[nodiscard]] gfx::texture_handle placeholder(uint32_t binding) const;
    [[nodiscard]] gfx::owned_handle<gfx::object_kind::resource_set>
    create_set(const program_table& programs, gfx::texture_handle albedo, gfx::sampler_handle sampler);
    [[nodiscard]] gfx::owned_handle<gfx::object_kind::resource_set> create_set(const program_table& programs,
                                                                               gfx::texture_handle albedo,
                                                                               gfx::sampler_handle sampler,
                                                                               const rigid_binding_table& bindings);

  private:
    void ensure_layout(const program_table& programs);
    gfx::device gpu_;
    resource_registry& resources_;
    resource_token layout_{};
    resource_token point_{};
    resource_token linear_{};
    std::array<resource_token, binding_count> defaults_{};
    std::vector<gfx::layout_element> elements_;
    rigid_binding_table bindings_;
};

} // namespace khaoz::render
