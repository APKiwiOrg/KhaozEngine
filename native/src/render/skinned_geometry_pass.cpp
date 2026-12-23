#include "skinned_geometry_pass.hpp"

#include "ambient_occlusion_pass.hpp"
#include "renderer_state.hpp"
#include "skinned_upload.hpp"

#include <algorithm>

namespace khaoz::render {
namespace {

using enum gfx::vertex_format;

constexpr std::string_view skinned_program = "model.skinned";
constexpr std::string_view palette_set = "model.skinned.palette";
constexpr std::array dynamic_slots{dynamic_uniform{0, 3}, dynamic_uniform{2, 0}};
constexpr std::array rest_stream{gfx::vertex_stream{96}};
constexpr std::array<gfx::vertex_attribute, 7> rest_attributes{{
    {0, 0, float3},
    {0, 12, float3},
    {0, 24, float4},
    {0, 40, float2},
    {0, 48, float4},
    {0, 64, float4},
    {0, 80, float4},
}};

const frame_pipeline& skinned_pipeline(pass_context& context, bool dissolving) {
    const auto layout = opaque_layout(context);
    const frame_outputs outputs{layout, layout.opaque_colors(), true};
    gfx::pipeline_desc desc{.streams = rest_stream, .attributes = rest_attributes};
    outputs.apply(desc);
    enable_depth(desc, gfx::compare::less_equal, true);
    return context.pipeline(
        {dissolving ? "model.skinned-dissolve" : skinned_program, layout.key().output.model_variant(), dynamic_slots},
        desc);
}

// A buffer that grew leaves the sets of an earlier output variant behind, and they would keep the old one alive.
gfx::set_handle replace_set(frame_targets& targets, std::string_view name, gfx::layout_handle layout,
                            std::span<const gfx::resource_binding> bindings, uint64_t slots) {
    const auto set = targets.resource_set(name, layout, bindings);
    targets.passes().release_sets_without(name, slots);
    return set;
}

} // namespace

void reserve_skinned_pipelines(pass_context& context) {
    if (context.targets.layout().key().output.motion)
        return; // A frame that writes motion refuses skins.
    for (const bool dissolving : {false, true})
        static_cast<void>(skinned_pipeline(context, dissolving));
    // The opaque pass already holds the other rigid pipeline.
    static_cast<void>(rigid_pipeline(context, "model.rigid-dissolve"));
}

const frame_pipeline& skinned_geometry_pass::create_pipeline(pass_context& context, bool dissolving) const {
    return skinned_pipeline(context, dissolving);
}

void skinned_geometry_pass::bind_shared_rows(pass_context& context) {
    const auto& shared = context.renderer.rigid.bindings();
    const auto row = [&](uint32_t slot) { return shared.shared(slot); };
    const auto& pipeline = any_pipeline();
    const auto header = uploads_.header();
    const auto palette = uploads_.palette();
    frame_set_ =
        replace_set(context.targets, skinned_program, pipeline.layout(0),
                    std::array{row(0), row(1), row(2), header, row(11), row(12), row(13), row(15), row(16), row(17)},
                    header.resource);
    palette_set_ = replace_set(context.targets, palette_set, pipeline.layout(2), std::array{palette}, palette.resource);
}

void skinned_geometry_pass::draw(const gfx::recorder& commands, uint32_t index, const packed_skin&,
                                 const skinned_mesh_view& mesh) const {
    commands.set_resource_set(0, frame_set_, index * static_cast<uint32_t>(sizeof(skin_header_slot)));
    commands.set_resource_set(1, mesh.skinned_set);
    commands.set_resource_set(2, palette_set_, index * skin_palette_bytes);
    commands.set_vertex_buffer(0, mesh.vertices);
    commands.set_index_buffer(mesh.indices, mesh.index_format);
    commands.draw_indexed(mesh.index_count);
}

} // namespace khaoz::render
