#pragma once

#include "recording_pass.hpp"
#include "shadow_cast_kind.hpp"

#include <array>
#include <cstdint>

namespace khaoz::render {

enum class cascade_route : uint8_t { opaque, dissolve, dissolve_inverted, cutout, cutout_inverted };

[[nodiscard]] cascade_route route_for(shadow_cast_kind kind, bool masked) noexcept;
[[nodiscard]] constexpr bool cuts_out(cascade_route route) noexcept { return route >= cascade_route::cutout; }
// A pipeline over the cascade atlas, whose spans the caller keeps alive.
[[nodiscard]] gfx::pipeline_desc cascade_caster_pipeline(std::span<const gfx::vertex_stream> streams,
                                                         std::span<const gfx::vertex_attribute> attributes,
                                                         gfx::cull_mode cull) noexcept;

// The pipelines that draw rigid casters into the cascade atlas, each created for the first span that needs it.
class cascade_depth_routes {
  public:
    void ensure(pass_context& context, cascade_route route, gfx::buffer_handle cascades);
    // Builds the set the routes that discard texels read the interior cut from.
    void bind_interior(pass_context& context);
    void bind(const gfx::recorder& commands, cascade_route route, uint32_t cascade) const;
    [[nodiscard]] gfx::owned_handle<gfx::object_kind::resource_set>
    create_albedo_set(const pass_context& context, cascade_route route, gfx::texture_handle albedo) const;
    void abandon() noexcept;

  private:
    using set_owner = gfx::owned_handle<gfx::object_kind::resource_set>;

    struct entry {
        const frame_pipeline* pipeline{};
        set_owner cascades;
    };

    std::array<entry, 5> entries_;
    gfx::layout_handle interior_layout_;
    gfx::set_handle interior_set_;
};

} // namespace khaoz::render
