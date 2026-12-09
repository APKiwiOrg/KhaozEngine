#include "frame_pipelines.hpp"

#include "gfx/recorder.hpp"

#include <algorithm>
#include <bit>
#include <tuple>

namespace khaoz::render {
namespace {

std::vector<std::vector<gfx::layout_element>> reflect_layouts(std::span<const gfx::shader_binding> bindings) {
    constexpr uint32_t graphics_set_slots = 32;
    std::array<size_t, graphics_set_slots> counts{};
    size_t set_count = 0;
    for (const auto& binding : bindings) {
        if (binding.set >= graphics_set_slots)
            throw frame_program_failure{KHAOZ_RENDER_REASON_PROGRAM_MALFORMED};
        ++counts.at(binding.set);
        set_count = std::max(set_count, size_t{binding.set} + 1);
    }

    std::vector<std::vector<gfx::layout_element>> sets(set_count);
    for (size_t slot = 0; slot < sets.size(); ++slot)
        sets[slot].resize(counts.at(slot));
    for (const auto& binding : bindings) {
        auto& set = sets.at(binding.set);
        if (binding.binding >= set.size())
            throw frame_program_failure{KHAOZ_RENDER_REASON_PROGRAM_MALFORMED};
        set[binding.binding] = {binding.kind, binding.stages};
    }
    return sets;
}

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
    const khaoz_render_program_key key{request.id.data(), request.variant.data(),
                                       static_cast<uint32_t>(request.id.size()),
                                       static_cast<uint32_t>(request.variant.size())};
    khaoz_render_program_refusal refusal{};
    resource_token token{};
    if (const auto status = programs.resolve(&key, token, refusal); status != KHAOZ_OK)
        throw frame_program_failure{status, refusal};
    const auto bindings = programs.graphics_bindings(request.id, request.variant);
    if (!bindings)
        throw frame_program_failure{KHAOZ_RENDER_REASON_PROGRAM_UNKNOWN};

    const auto sets = reflect_layouts(*bindings);
    layouts_.reserve(sets.size());
    for (uint32_t slot = 0; slot < sets.size(); ++slot) {
        const auto& elements = sets[slot];
        if (elements.empty())
            empty_slots_.push_back(slot);
        if (slot == 0 && set_zero.id() != 0) {
            layouts_.push_back(set_zero);
        } else {
            layouts_.push_back(owned_layouts_.emplace_back(gpu.create_layout(elements)).borrow());
        }
    }
    description.program = resources.borrow<gfx::object_kind::program>(token);
    description.layouts = layouts_;
    pipeline_ = gpu.create_pipeline(description);
}

void frame_pipeline::bind(const gfx::recorder& commands, std::span<const gfx::graphics_set_binding> sets) const {
    commands.set_pipeline(pipeline());
    for (const auto slot : empty_slots_)
        commands.set_resource_set(slot, {});
    for (const auto& binding : sets)
        commands.set_resource_set(binding.slot, binding.set, binding.dynamic_offset);
}

void frame_pipeline::abandon() noexcept {
    pipeline_.abandon();
    for (auto& layout : owned_layouts_)
        layout.abandon();
}

frame_pipeline_cache::entry::entry(gfx::device gpu, program_table& programs, const resource_registry& resources,
                                   frame_pipeline_request request, const gfx::pipeline_desc& desc,
                                   gfx::layout_handle shared_layout)
    : variant(request.variant), streams(desc.streams.begin(), desc.streams.end()),
      attributes(desc.attributes.begin(), desc.attributes.end()), colors(desc.colors.begin(), desc.colors.end()),
      description(desc), set_zero(shared_layout), pipeline(gpu, programs, resources, request, desc, shared_layout) {
    description.program = {};
    description.layouts = {};
    description.streams = {};
    description.attributes = {};
    description.colors = {};
}

bool frame_pipeline_cache::entry::matches(std::string_view requested_variant, const gfx::pipeline_desc& desc,
                                          gfx::layout_handle shared_layout) const {
    return variant == requested_variant && set_zero.id() == shared_layout.id() &&
           pipeline_settings(description) == pipeline_settings(desc) && std::ranges::equal(colors, desc.colors) &&
           std::ranges::equal(streams, desc.streams) && std::ranges::equal(attributes, desc.attributes);
}

const frame_pipeline& frame_pipeline_cache::ensure(gfx::device gpu, program_table& programs,
                                                   const resource_registry& resources, frame_pipeline_request request,
                                                   const gfx::pipeline_desc& description, gfx::layout_handle set_zero) {
    auto group = entries_.lower_bound(request.id);
    if (group == entries_.end() || group->first != request.id)
        group = entries_.try_emplace(group, std::string{request.id});
    auto& variants = group->second;
    const auto entry = std::ranges::find_if(
        variants, [&](const auto& candidate) { return candidate.matches(request.variant, description, set_zero); });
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
