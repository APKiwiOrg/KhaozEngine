#include "frame_pipelines.hpp"

#include "gfx/recorder.hpp"

#include <algorithm>
#include <stdexcept>

namespace khaoz::render {
namespace {

using enum gfx::vertex_format;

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

void enable_depth(gfx::pipeline_desc& pipeline, gfx::compare comparison, bool write) {
    if (!pipeline.depth)
        throw std::invalid_argument("A depth-tested frame pipeline needs a depth attachment");
    pipeline.depth->test = true;
    pipeline.depth->write = write;
    pipeline.depth->comparison = comparison;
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

const frame_pipeline& frame_pipeline_cache::ensure(gfx::device gpu, program_table& programs,
                                                   const resource_registry& resources, frame_pipeline_request request,
                                                   const gfx::pipeline_desc& description, gfx::layout_handle set_zero) {
    const key_less::key_view view{request.id, request.variant, request.output, description.sample_count};
    const auto entry = entries_.lower_bound(view);
    if (entry != entries_.end() && !key_less{}(view, entry->first))
        return entry->second;
    return entries_
        .try_emplace(
            entry, key{std::string{request.id}, std::string{request.variant}, request.output, description.sample_count},
            gpu, programs, resources, request, description, set_zero)
        ->second;
}

void frame_pipeline_cache::abandon() noexcept {
    for (auto& [_, pipeline] : entries_)
        pipeline.abandon();
}

gfx::pipeline_desc rigid_pipeline(const frame_outputs& outputs) {
    gfx::pipeline_desc description{.streams = rigid_streams, .attributes = rigid_attributes};
    outputs.apply(description);
    enable_depth(description, gfx::compare::less_equal, true);
    return description;
}

gfx::pipeline_desc starfield_pipeline(const frame_outputs& outputs) {
    auto description = post_pipeline(outputs);
    enable_depth(description, gfx::compare::equal, false);
    return description;
}

gfx::pipeline_desc post_pipeline(const frame_outputs& outputs) {
    gfx::pipeline_desc description{.depth_clip = false};
    outputs.apply(description);
    return description;
}

gfx::pipeline_desc line_pipeline(const frame_outputs& outputs) {
    auto description = post_pipeline(outputs);
    description.streams = line_streams;
    description.attributes = line_attributes;
    description.primitives = gfx::topology::line_list;
    return description;
}

} // namespace khaoz::render
