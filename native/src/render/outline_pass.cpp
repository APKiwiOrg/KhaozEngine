#include "outline_pass.hpp"

#include "renderer_state.hpp"

#include <algorithm>
#include <array>

namespace khaoz::render {
namespace {

using binding = gfx::resource_binding;
using enum frame_target;
using enum gfx::vertex_format;

constexpr std::array part_streams{gfx::vertex_stream{64}};
constexpr std::array<gfx::vertex_attribute, 4> part_attributes{
    {{0, 0, float3}, {0, 12, float3}, {0, 24, float4}, {0, 40, float2}}};
constexpr std::array part_slot{dynamic_uniform{0, 0}};
constexpr std::array full_colors{gfx::color_attachment{outline_coverage_format}};
constexpr std::array visible_colors{gfx::color_attachment{outline_visible_format},
                                    gfx::color_attachment{outline_depth_format}};

// The visible mask only tests the scene depth, so the pass reads it and later readers find it unchanged.
constexpr std::array outline_reads{recording_target{host}, recording_target{depth}, recording_target{depth_color}};
constexpr std::array outline_writes{recording_target{host}};

const frame_pipeline& mask_pipeline(pass_context& context, std::string_view program,
                                    std::span<const gfx::color_attachment> colors, bool writes_depth) {
    const auto scene_depth = context.targets.layout().describe(depth);
    return context.pipeline(
        {program, {}, part_slot},
        {.streams = part_streams,
         .attributes = part_attributes,
         .colors = colors,
         .depth = gfx::depth_attachment{scene_depth.format, true, writes_depth, gfx::compare::less_equal},
         .sample_count = scene_depth.sample_count});
}

} // namespace

pass_access outline_pass::access(const pass_context& context) const {
    const auto& assets = context.renderer.assets;
    const bool drawn = std::ranges::any_of(context.frame.images.outlines.meshes,
                                           [&](uint64_t key) { return assets.mesh_for_packet(key).has_value(); });
    return {.reads = outline_reads, .writes = outline_writes, .active = drawn};
}

void outline_pass::prepare(pass_context& context) {
    const auto& groups = context.frame.images.outlines.groups;
    full_ = &mask_pipeline(context, "outline.rigid-full", full_colors, true);
    visible_ = std::ranges::any_of(groups, &outline_run::occluded)
                   ? &mask_pipeline(context, "outline.rigid-visible", visible_colors, false)
                   : nullptr;
    masks_ = outline_masks::ensure(context.targets);
    prepare_parts(context);
    prepare_composites(context);
}

void outline_pass::prepare_parts(pass_context& context) {
    const auto& images = context.frame.images.outlines;
    const auto& rigid = context.renderer.rigid;
    auto& targets = context.targets;
    slots_.reserve(context, images.slots.size());
    draw_set_ = targets.resource_set("outline.draw", full_->layout(0),
                                     std::array{binding{slots_.buffer().id(), 0, outline_uniform_bytes}});
    const binding linear{rigid.linear_sampler().id()};
    opaque_set_ = targets.resource_set("outline.material", full_->layout(1),
                                       std::array{binding{rigid.placeholder(3).id()}, linear});
    interior_set_ =
        targets.resource_set("outline.interior", full_->layout(2),
                             std::array{binding{rigid.placeholder(14).id()}, binding{rigid.point_sampler().id()}});
    cutouts_.clear();
    for (const auto key : images.meshes) {
        const auto mesh = context.renderer.assets.mesh_for_packet(key);
        if (mesh && mesh->cuts_out_shadow() && !cutouts_.contains(mesh->albedo.id()))
            cutouts_.emplace(mesh->albedo.id(), context.renderer.gpu.create_set(
                                                    full_->layout(1), std::array{binding{mesh->albedo.id()}, linear}));
    }
}

void outline_pass::prepare_composites(pass_context& context) {
    auto outputs = context.host_outputs;
    auto& target = outputs.colors.front();
    target.blend = true;
    target.source_color = target.source_alpha = gfx::blend_factor::source_alpha;
    target.destination_color = target.destination_alpha = gfx::blend_factor::inverse_source_alpha;
    composite_ = &context.pipeline({"outline.composite", {}}, post_pipeline(outputs));
    const auto count = context.frame.images.outlines.composites.size();
    while (composites_.size() < count)
        composites_.emplace_back().ensure(context.renderer.gpu);
    const auto& rigid = context.renderer.rigid;
    composite_sets_.clear();
    for (uint32_t group = 0; group < count; ++group)
        composite_sets_.push_back(context.targets.passes().resource_set(
            "outline.composite", composite_->layout(0),
            std::array{binding{masks_.coverage.sampled.id()}, binding{masks_.visible.sampled.id()},
                       binding{masks_.visible_depth.sampled.id()}, binding{context.targets.texture(depth_color).id()},
                       binding{rigid.point_sampler().id()}, binding{rigid.linear_sampler().id()},
                       composites_[group].binding()},
            group));
}

uint32_t outline_pass::draw_parts(pass_context& context, const outline_run& group,
                                  const frame_pipeline& pipeline) const {
    const auto& commands = context.commands;
    const auto& meshes = context.frame.images.outlines.meshes;
    uint32_t drawn = 0;
    for (auto slot = group.first; slot < group.first + group.count; ++slot) {
        const auto mesh = context.renderer.assets.mesh_for_packet(meshes[slot]);
        if (!mesh)
            continue;
        const auto cutout = cutouts_.find(mesh->albedo.id());
        pipeline.bind(
            commands,
            std::array{gfx::graphics_set_binding{0, draw_set_, slot * uint32_t{sizeof(outline_slot)}},
                       gfx::graphics_set_binding{1, cutout == cutouts_.end() ? opaque_set_ : cutout->second.borrow()},
                       gfx::graphics_set_binding{2, interior_set_}});
        commands.set_vertex_buffer(0, mesh->vertices);
        commands.set_index_buffer(mesh->indices, mesh->index_format);
        commands.draw_indexed(mesh->index_count);
        ++drawn;
    }
    return drawn;
}

void outline_pass::record(pass_context& context) {
    const auto& commands = context.commands;
    const auto& images = context.frame.images.outlines;
    const auto background = context.frame.post.clear_color[0];
    upload(commands, slots_.buffer(), images.slots);
    for (std::size_t group = 0; group < images.composites.size(); ++group)
        upload(commands, composites_[group].buffer(), std::span{&images.composites[group], 1});
    uint32_t draws = 0;
    for (std::size_t index = 0; index < images.groups.size(); ++index) {
        const auto& group = images.groups[index];
        commands.set_framebuffer(masks_.full);
        commands.clear_color(0, {});
        commands.clear_depth(1.0F);
        const auto parts = draw_parts(context, group, *full_);
        if (parts == 0)
            continue;
        masks_.coverage.finish(commands);
        masks_.coverage.publish(context.diagnostics, KHAOZ_RENDER_DIAGNOSTIC_OUTLINE_COVERAGE);
        draws += parts + 1;
        if (group.occluded) {
            commands.set_framebuffer(masks_.visible_only);
            commands.clear_color(0, {});
            commands.clear_color(1, {background, 0.0F, 0.0F, 0.0F});
            draws += draw_parts(context, group, *visible_);
            masks_.visible.finish(commands);
            masks_.visible_depth.finish(commands);
            masks_.visible.publish(context.diagnostics, KHAOZ_RENDER_DIAGNOSTIC_OUTLINE_VISIBLE);
            masks_.visible_depth.publish(context.diagnostics, KHAOZ_RENDER_DIAGNOSTIC_OUTLINE_VISIBLE_DEPTH);
        }
        commands.set_framebuffer(context.host_target);
        fullscreen(commands, *composite_, composite_sets_[index]);
    }
    context.result.recorded_draw_count += draws;
    context.result.scene_draw_count += draws;
    ++context.result.recorded_pass_count;
}

void outline_pass::publish() noexcept {
    slots_.publish();
    published_composites_ = composites_.size();
    cutouts_.clear();
}

void outline_pass::discard() noexcept {
    slots_.discard();
    while (composites_.size() > published_composites_)
        composites_.pop_back();
    cutouts_.clear();
}

void outline_pass::abandon() noexcept {
    slots_.abandon();
    for (auto& uniform : composites_)
        uniform.abandon();
    for (auto& [_, set] : cutouts_)
        set.abandon();
}

} // namespace khaoz::render
