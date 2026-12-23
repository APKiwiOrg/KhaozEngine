#include "frame_pipelines.hpp"

#include "gfx/recorder.hpp"

#include <algorithm>
#include <bit>
#include <tuple>

namespace khaoz::render {
namespace {

auto pipeline_settings(const gfx::pipeline_desc& desc) {
    return std::tuple{
        desc.depth, desc.sample_count, desc.primitives, desc.cull,
        desc.fill,  desc.winding,      desc.depth_clip, std::bit_cast<std::array<uint32_t, 4>>(desc.blend_constant)};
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

frame_outputs::frame_outputs(const frame_target_layout& layout, std::span<const frame_target> attachments,
                             bool has_depth)
    : count(static_cast<uint32_t>(attachments.size())),
      samples(attachments.empty() ? 1 : layout.describe(attachments.front()).sample_count) {
    std::ranges::transform(attachments, colors.begin(),
                           [&](auto target) { return gfx::color_attachment{layout.describe(target).format}; });
    if (has_depth) {
        const auto description = layout.describe(frame_target::depth);
        depth = gfx::depth_attachment{description.format};
        samples = description.sample_count;
    }
}

void frame_outputs::apply(gfx::pipeline_desc& pipeline) const {
    pipeline.colors = std::span{colors}.first(count);
    pipeline.depth = depth;
    pipeline.sample_count = samples;
}

frame_pipeline::frame_pipeline(gfx::device gpu, program_table& programs, const resource_registry& resources,
                               frame_pipeline_request request, gfx::pipeline_desc description,
                               gfx::layout_handle set_zero) {
    const auto bindings = programs.graphics_bindings(request.id, request.variant);
    if (bindings)
        require_dynamic_uniforms(*bindings, request.dynamic);
    const auto token = program_token(programs, request.id, request.variant);
    if (!bindings)
        throw frame_program_failure{KHAOZ_RENDER_REASON_PROGRAM_UNKNOWN};
    layouts_ = program_layouts{gpu, *bindings, request.dynamic, set_zero};
    description.program = resources.borrow<gfx::object_kind::program>(token);
    description.layouts = layouts_.handles();
    pipeline_ = gpu.create_pipeline(description);
}

void frame_pipeline::bind(const gfx::recorder& commands, std::span<const gfx::graphics_set_binding> sets) const {
    commands.set_pipeline(pipeline());
    for (const auto slot : layouts_.empty_slots())
        commands.set_resource_set(slot, {});
    for (const auto& binding : sets)
        commands.set_resource_set(binding.slot, binding.set, binding.dynamic_offset);
}

void frame_pipeline::abandon() noexcept {
    pipeline_.abandon();
    layouts_.abandon();
}

frame_pipeline_cache::entry::entry(gfx::device gpu, program_table& programs, const resource_registry& resources,
                                   frame_pipeline_request request, const gfx::pipeline_desc& desc,
                                   gfx::layout_handle shared_layout)
    : variant(request.variant), dynamic(request.dynamic.begin(), request.dynamic.end()),
      streams(desc.streams.begin(), desc.streams.end()), attributes(desc.attributes.begin(), desc.attributes.end()),
      colors(desc.colors.begin(), desc.colors.end()), description(desc), set_zero(shared_layout),
      pipeline(gpu, programs, resources, request, desc, shared_layout) {
    description.program = {};
    description.layouts = {};
    description.streams = {};
    description.attributes = {};
    description.colors = {};
}

bool frame_pipeline_cache::entry::matches(const frame_pipeline_request& request, const gfx::pipeline_desc& desc,
                                          gfx::layout_handle shared_layout) const {
    return variant == request.variant && std::ranges::equal(dynamic, request.dynamic) &&
           set_zero.id() == shared_layout.id() && pipeline_settings(description) == pipeline_settings(desc) &&
           std::ranges::equal(colors, desc.colors) && std::ranges::equal(streams, desc.streams) &&
           std::ranges::equal(attributes, desc.attributes);
}

const frame_pipeline& frame_pipeline_cache::ensure(gfx::device gpu, program_table& programs,
                                                   const resource_registry& resources, frame_pipeline_request request,
                                                   const gfx::pipeline_desc& description, gfx::layout_handle set_zero) {
    auto group = entries_.lower_bound(request.id);
    if (group == entries_.end() || group->first != request.id)
        group = entries_.try_emplace(group, std::string{request.id});
    auto& variants = group->second;
    const auto entry = std::ranges::find_if(
        variants, [&](const auto& candidate) { return candidate.matches(request, description, set_zero); });
    if (entry != variants.end())
        return entry->pipeline;
    return variants.emplace_back(gpu, programs, resources, request, description, set_zero).pipeline;
}

void frame_pipeline_cache::abandon() noexcept {
    for (auto& [_, variants] : entries_)
        for (auto& entry : variants)
            entry.pipeline.abandon();
}

} // namespace khaoz::render
