#include "cascade_depth_routes.hpp"

#include "directional_cascade_images.hpp"
#include "renderer_state.hpp"
#include "shadow_caster_streams.hpp"

#include <array>
#include <string_view>

namespace khaoz::render {
namespace {

using enum gfx::pixel_format;

constexpr std::array atlas_colors{gfx::color_attachment{r32_float}};
constexpr gfx::depth_attachment atlas_depth{d32_float_s8_uint, true, true, gfx::compare::less_equal};
constexpr std::array cascade_window{dynamic_uniform{0, 0}};
constexpr std::array<std::string_view, 5> programs{"shadow.cascade", "shadow.cascade-dissolve",
                                                   "shadow.cascade-dissolve-inverted", "shadow.cascade-cutout",
                                                   "shadow.cascade-cutout-inverted"};

constexpr std::size_t index(cascade_route route) noexcept { return static_cast<std::size_t>(route); }
constexpr uint32_t interior_slot(cascade_route route) noexcept { return cuts_out(route) ? 2U : 1U; }

} // namespace

cascade_route route_for(shadow_cast_kind kind, bool masked) noexcept {
    if (kind == shadow_cast_kind::dissolving_inverted)
        return masked ? cascade_route::cutout_inverted : cascade_route::dissolve_inverted;
    if (masked)
        return cascade_route::cutout;
    return kind == shadow_cast_kind::dissolving ? cascade_route::dissolve : cascade_route::opaque;
}

gfx::pipeline_desc cascade_caster_pipeline(std::span<const gfx::vertex_stream> streams,
                                           std::span<const gfx::vertex_attribute> attributes,
                                           gfx::cull_mode cull) noexcept {
    return {.streams = streams, .attributes = attributes, .colors = atlas_colors, .depth = atlas_depth, .cull = cull};
}

void cascade_depth_routes::ensure(pass_context& context, cascade_route route, gfx::buffer_handle cascades) {
    const auto gpu = context.renderer.gpu;
    auto& entry = entries_.at(index(route));
    const bool solid = route == cascade_route::opaque;
    if (entry.cascades.borrow().id() == 0) {
        const auto description =
            cascade_caster_pipeline(caster_streams,
                                    solid ? std::span<const gfx::vertex_attribute>{solid_caster_attributes}
                                          : std::span<const gfx::vertex_attribute>{dissolving_caster_attributes},
                                    cuts_out(route) ? gfx::cull_mode::none : gfx::cull_mode::front);
        entry.pipeline = &context.pipeline({programs.at(index(route)), {}, cascade_window}, description);
        entry.cascades =
            gpu.create_set(entry.pipeline->layout(0),
                           std::array{gfx::resource_binding{cascades.id(), 0, solid ? 64 : cascade_depth_slot_bytes}});
    }
    if (!solid && interior_.borrow().id() == 0) {
        const auto& rigid = context.renderer.rigid;
        interior_ = gpu.create_set(entry.pipeline->layout(interior_slot(route)),
                                   std::array{gfx::resource_binding{rigid.placeholder(14).id()},
                                              gfx::resource_binding{rigid.point_sampler().id()}});
    }
}

void cascade_depth_routes::bind(const gfx::recorder& commands, cascade_route route, uint32_t cascade) const {
    const auto& entry = entries_.at(index(route));
    entry.pipeline->bind(commands, std::array{gfx::graphics_set_binding{0, entry.cascades.borrow(),
                                                                        cascade * cascade_depth_slot_bytes}});
    if (route != cascade_route::opaque)
        commands.set_resource_set(interior_slot(route), interior_.borrow());
}

gfx::owned_handle<gfx::object_kind::resource_set>
cascade_depth_routes::create_albedo_set(const pass_context& context, cascade_route route,
                                        gfx::texture_handle albedo) const {
    return context.renderer.gpu.create_set(
        entries_.at(index(route)).pipeline->layout(1),
        std::array{gfx::resource_binding{albedo.id()},
                   gfx::resource_binding{context.renderer.rigid.linear_sampler().id()}});
}

void cascade_depth_routes::abandon() noexcept {
    interior_.abandon();
    for (auto& entry : entries_)
        entry.cascades.abandon();
}

} // namespace khaoz::render
