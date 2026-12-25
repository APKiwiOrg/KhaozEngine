#include "outline_pass.hpp"

#include "renderer_state.hpp"
#include "rest_vertex_layout.hpp"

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
constexpr std::array rigid_slots{dynamic_uniform{0, 0}};
constexpr std::array posed_slots{dynamic_uniform{0, 0}, dynamic_uniform{2, 0}};
constexpr std::array full_colors{gfx::color_attachment{outline_coverage_format}};
constexpr std::array visible_colors{gfx::color_attachment{outline_visible_format},
                                    gfx::color_attachment{outline_depth_format}};

// The visible mask only tests the scene depth, so the pass reads it and later readers find it unchanged.
constexpr std::array outline_reads{recording_target{host}, recording_target{depth}, recording_target{depth_color}};
constexpr std::array outline_writes{recording_target{host}};

struct mask_shape {
    std::string_view rigid;
    std::string_view posed;
    std::span<const gfx::color_attachment> colors;
    bool writes_depth;
};

constexpr mask_shape full_mask{"outline.rigid-full", "outline.skinned-full", full_colors, true};
constexpr mask_shape visible_mask{"outline.rigid-visible", "outline.skinned-visible", visible_colors, false};

outline_mask_programs mask_programs(pass_context& context, const mask_shape& mask) {
    const auto scene_depth = context.targets.layout().describe(depth);
    gfx::pipeline_desc description{
        .streams = part_streams,
        .attributes = part_attributes,
        .colors = mask.colors,
        .depth = gfx::depth_attachment{scene_depth.format, true, mask.writes_depth, gfx::compare::less_equal},
        .sample_count = scene_depth.sample_count};
    outline_mask_programs programs{.rigid = &context.pipeline({mask.rigid, {}, rigid_slots}, description)};
    if (!context.frame.images.outlines.poses.palettes.empty()) {
        description.streams = rest_streams;
        description.attributes = rest_attributes;
        programs.posed = &context.pipeline({mask.posed, {}, posed_slots}, description);
    }
    return programs;
}

struct outline_mesh {
    gfx::buffer_handle vertices;
    gfx::buffer_handle indices;
    uint32_t index_count;
    gfx::index_format index_format;
    gfx::texture_handle cutout; // The albedo of a part that cuts out, or nothing.
};

template <typename Mesh> outline_mesh describe(const Mesh& mesh, bool cuts_out) {
    return {mesh.vertices, mesh.indices, mesh.index_count, mesh.index_format,
            cuts_out ? mesh.albedo : gfx::texture_handle{}};
}

std::optional<outline_mesh> find_mesh(const asset_store& assets, const outline_part& part) {
    if (part.geometry == outline_geometry::rigid) {
        const auto mesh = assets.mesh_for_packet(part.mesh_key);
        return mesh ? std::optional{describe(*mesh, mesh->cuts_out_shadow())} : std::nullopt;
    }
    const auto skin = assets.skinned_mesh_for_packet(part.mesh_key);
    return skin ? std::optional{describe(*skin, skin->cuts_out())} : std::nullopt;
}

bool holds_a_mesh(const asset_store& assets, std::span<const outline_part> parts) {
    return std::ranges::any_of(parts, [&](const auto& part) { return find_mesh(assets, part).has_value(); });
}

} // namespace

pass_access outline_pass::access(const pass_context& context) const {
    const bool drawn = holds_a_mesh(context.renderer.assets, context.frame.images.outlines.parts);
    return {.reads = outline_reads, .writes = outline_writes, .active = drawn};
}

void outline_pass::prepare(pass_context& context) {
    const auto& images = context.frame.images.outlines;
    const bool occluded = std::ranges::any_of(images.groups, &outline_run::occluded);
    full_ = mask_programs(context, full_mask);
    visible_ = occluded ? mask_programs(context, visible_mask) : outline_mask_programs{};
    masks_ = outline_masks::ensure(context.targets);
    prepare_parts(context);
    poses_.prepare(context, full_.posed);
    prepare_composites(context);
}

void outline_pass::prepare_parts(pass_context& context) {
    const auto& images = context.frame.images.outlines;
    const auto& rigid = context.renderer.rigid;
    auto& targets = context.targets;
    slots_.reserve(context, images.slots.size());
    const auto& program = *full_.rigid;
    draw_set_ = targets.resource_set("outline.draw", program.layout(0),
                                     std::array{binding{slots_.buffer().id(), 0, outline_uniform_bytes}});
    const binding linear{rigid.linear_sampler().id()};
    opaque_set_ = targets.resource_set("outline.material", program.layout(1),
                                       std::array{binding{rigid.placeholder(3).id()}, linear});
    interior_set_ =
        targets.resource_set("outline.interior", program.layout(2),
                             std::array{binding{rigid.placeholder(14).id()}, binding{rigid.point_sampler().id()}});
    cutouts_.clear();
    for (const auto& part : images.parts) {
        const auto mesh = find_mesh(context.renderer.assets, part);
        const auto albedo = mesh ? mesh->cutout.id() : 0;
        if (albedo != 0 && !cutouts_.contains(albedo))
            cutouts_.emplace(albedo,
                             context.renderer.gpu.create_set(program.layout(1), std::array{binding{albedo}, linear}));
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
                                  const outline_mask_programs& programs) const {
    const auto& commands = context.commands;
    const auto& parts = context.frame.images.outlines.parts;
    uint32_t drawn = 0;
    for (auto slot = group.first; slot < group.first + group.count; ++slot) {
        const auto& part = parts[slot];
        const auto mesh = find_mesh(context.renderer.assets, part);
        if (!mesh)
            continue;
        const bool posed = part.geometry == outline_geometry::posed;
        const bool deformed = part.geometry == outline_geometry::deformed;
        const auto cutout = cutouts_.find(mesh->cutout.id());
        const auto& program = posed ? *programs.posed : *programs.rigid;
        program.bind(
            commands,
            std::array{gfx::graphics_set_binding{0, draw_set_, slot * uint32_t{sizeof(outline_slot)}},
                       gfx::graphics_set_binding{1, cutout == cutouts_.end() ? opaque_set_ : cutout->second.borrow()},
                       posed ? poses_.palette(part) : gfx::graphics_set_binding{2, interior_set_}});
        commands.set_vertex_buffer(0, deformed ? poses_.vertices() : mesh->vertices);
        commands.set_index_buffer(mesh->indices, mesh->index_format);
        commands.draw_indexed(mesh->index_count, 1, 0, deformed ? static_cast<int32_t>(part.pose) : 0);
        ++drawn;
    }
    return drawn;
}

void outline_pass::record(pass_context& context) {
    const auto& commands = context.commands;
    const auto& images = context.frame.images.outlines;
    const auto background = context.frame.post.clear_color[0];
    upload(commands, slots_.buffer(), images.slots);
    poses_.record(context);
    for (std::size_t group = 0; group < images.composites.size(); ++group)
        upload(commands, composites_[group].buffer(), std::span{&images.composites[group], 1});
    uint32_t draws = 0;
    for (std::size_t index = 0; index < images.groups.size(); ++index) {
        const auto& group = images.groups[index];
        // The masks keep the last group that draws.
        if (!holds_a_mesh(context.renderer.assets, std::span{images.parts}.subspan(group.first, group.count)))
            continue;
        commands.set_framebuffer(masks_.full);
        commands.clear_color(0, {});
        commands.clear_depth(1.0F);
        draws += draw_parts(context, group, full_) + 1;
        masks_.coverage.finish(commands);
        context.diagnostics.outline_coverage = masks_.coverage.recorded();
        if (group.occluded) {
            commands.set_framebuffer(masks_.visible_only);
            commands.clear_color(0, {});
            commands.clear_color(1, {background, 0.0F, 0.0F, 0.0F});
            draws += draw_parts(context, group, visible_);
            masks_.visible.finish(commands);
            masks_.visible_depth.finish(commands);
            context.diagnostics.outline_visible = masks_.visible.recorded();
            context.diagnostics.outline_visible_depth = masks_.visible_depth.recorded();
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
    poses_.publish();
    published_composites_ = composites_.size();
    cutouts_.clear();
}

void outline_pass::discard() noexcept {
    slots_.discard();
    poses_.discard();
    while (composites_.size() > published_composites_)
        composites_.pop_back();
    cutouts_.clear();
}

void outline_pass::abandon() noexcept {
    slots_.abandon();
    poses_.abandon();
    for (auto& uniform : composites_)
        uniform.abandon();
    for (auto& [_, set] : cutouts_)
        set.abandon();
}

} // namespace khaoz::render
