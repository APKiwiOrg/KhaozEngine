#include "frame_pipelines.hpp"

#include "gfx/recorder.hpp"

#include <algorithm>

namespace khaoz::render {
namespace {

using enum gfx::vertex_format;

constexpr std::array opaque_colors{gfx::color_attachment{frame_color_format},
                                   gfx::color_attachment{frame_normal_format},
                                   gfx::color_attachment{frame_depth_color_format}};
constexpr std::array post_colors{gfx::color_attachment{frame_color_format}};
constexpr std::array rigid_streams{gfx::vertex_stream{64}, gfx::vertex_stream{128, 1}};
constexpr std::array<gfx::vertex_attribute, 15> rigid_attributes{{
    {0, 0, float3},
    {0, 12, float3},
    {0, 24, float4},
    {0, 40, float2},
    {0, 48, float4},
    {1, 0, float4},
    {1, 16, float4},
    {1, 32, float4},
    {1, 48, float4},
    {1, 64, float4},
    {1, 80, float4},
    {1, 96, float4},
    {1, 112, float1},
    {1, 116, float2},
    {1, 124, float1},
}};
constexpr std::array line_streams{gfx::vertex_stream{28}};
constexpr std::array<gfx::vertex_attribute, 2> line_attributes{{{0, 0, float3}, {0, 12, float4}}};

gfx::layout_handle resolve_layout(gfx::device gpu, const program_table& programs, const khaoz_render_program_key& key,
                                  gfx::owned_handle<gfx::object_kind::resource_layout>& owner) {
    const std::string_view id{key.id, key.id_bytes};
    const auto bindings = programs.graphics_bindings(id);
    if (!bindings)
        throw frame_program_failure{KHAOZ_RENDER_REASON_PROGRAM_UNKNOWN};
    std::vector<gfx::layout_element> elements(bindings->size());
    for (const auto& binding : *bindings) {
        if (binding.set != 0 || binding.binding >= elements.size())
            throw frame_program_failure{KHAOZ_RENDER_REASON_PROGRAM_MALFORMED};
        elements[binding.binding] = {binding.kind, binding.stages};
    }
    owner = gpu.create_layout(elements);
    return owner.borrow();
}

} // namespace

frame_outputs::frame_outputs(const khaoz_render_renderer_desc& desc)
    : count(desc.host_color_count), samples(desc.host_sample_count) {
    const auto formats = std::span{desc.host_color_formats}.first(count);
    std::ranges::transform(formats, colors.begin(),
                           [](auto format) { return gfx::color_attachment{static_cast<gfx::pixel_format>(format)}; });
    if (desc.host_depth_format != KHAOZ_RENDER_NO_DEPTH)
        depth = gfx::depth_attachment{static_cast<gfx::pixel_format>(desc.host_depth_format)};
}

void frame_outputs::apply(gfx::pipeline_desc& pipeline) const {
    pipeline.colors = std::span{colors}.first(count);
    pipeline.depth = depth;
    pipeline.sample_count = samples;
}

void frame_pipeline::ensure(gfx::device gpu, program_table& programs, const resource_registry& resources,
                            std::string_view id, gfx::pipeline_desc description, gfx::layout_handle existing_layout) {
    if (pipeline_.borrow().id() != 0)
        return;
    const khaoz_render_program_key key{id.data(), nullptr, static_cast<uint32_t>(id.size()), 0};
    khaoz_render_program_refusal refusal{};
    resource_token token{};
    if (const auto status = programs.resolve(&key, token, refusal); status != KHAOZ_OK)
        throw frame_program_failure{status, refusal};
    gfx::owned_handle<gfx::object_kind::resource_layout> layout_owner;
    const auto layout = existing_layout.id() != 0 ? existing_layout : resolve_layout(gpu, programs, key, layout_owner);
    const std::array layouts{layout};
    description.program = resources.borrow<gfx::object_kind::program>(token);
    description.layouts = layouts;
    pipeline_ = gpu.create_pipeline(description);
    owned_layout_ = std::move(layout_owner);
    layout_ = layout;
}

void frame_pipeline::bind(const gfx::recorder& commands, gfx::set_handle set) const {
    commands.set_pipeline(pipeline());
    commands.set_resource_set(0, set);
}

void frame_pipeline::abandon() noexcept {
    pipeline_.abandon();
    owned_layout_.abandon();
}

gfx::pipeline_desc rigid_pipeline() {
    return {.streams = rigid_streams,
            .attributes = rigid_attributes,
            .colors = opaque_colors,
            .depth = gfx::depth_attachment{frame_depth_format, true, true, gfx::compare::less_equal}};
}

gfx::pipeline_desc starfield_pipeline() {
    return {.colors = post_colors,
            .depth = gfx::depth_attachment{frame_depth_format, true, false, gfx::compare::equal},
            .depth_clip = false};
}

gfx::pipeline_desc post_pipeline() { return {.colors = post_colors, .depth_clip = false}; }

gfx::pipeline_desc blit_pipeline(const frame_outputs& outputs) {
    gfx::pipeline_desc description{.depth_clip = false};
    outputs.apply(description);
    return description;
}

gfx::pipeline_desc line_pipeline(const frame_outputs& outputs) {
    gfx::pipeline_desc description{.streams = line_streams,
                                   .attributes = line_attributes,
                                   .primitives = gfx::topology::line_list,
                                   .depth_clip = false};
    outputs.apply(description);
    return description;
}

} // namespace khaoz::render
