#include "water_pass.hpp"

#include "p4_environment_passes.hpp"
#include "p4_output_passes.hpp"
#include "renderer_state.hpp"

#include <algorithm>

namespace khaoz::render {
namespace {

using binding = gfx::resource_binding;
using enum frame_target;

constexpr std::string_view water_program = "water.surface";
constexpr std::array water_targets{recording_target{color}, recording_target{depth}, recording_target{depth_color},
                                   atmosphere_sky_view_target[0]};
constexpr std::array ms_water_targets{ms_scene_color, water_targets[1], water_targets[2], water_targets[3]};
constexpr std::array water_stream{gfx::vertex_stream{sizeof(frame_vec3)}};
constexpr std::array water_attribute{gfx::vertex_attribute{0, 0, gfx::vertex_format::float3}};
constexpr std::array water_slot_uniform{dynamic_uniform{0, 6}};

constexpr uint32_t quad_side = 2;
constexpr uint32_t grid_side = KHAOZ_RENDER_WATER_GRID_RESOLUTION;

constexpr uint32_t index_count(uint32_t side) noexcept { return (side - 1) * (side - 1) * 6; }

void ensure_indices(gfx::device gpu, gfx::owned_handle<gfx::object_kind::buffer>& target, uint32_t side) {
    if (target.borrow().id() != 0)
        return;
    std::vector<uint32_t> indices;
    indices.reserve(index_count(side));
    for (uint32_t row = 0; row + 1 < side; ++row)
        for (uint32_t column = 0; column + 1 < side; ++column) {
            const uint32_t first = row * side + column;
            const uint32_t below = first + side;
            indices.insert(indices.end(), {first, below, first + 1, first + 1, below, below + 1});
        }
    const auto bytes = std::as_bytes(std::span{indices});
    auto buffer = gpu.create_buffer(static_cast<uint32_t>(bytes.size()), gfx::buffer_usage::index);
    gpu.upload_buffer(buffer.borrow(), 0, bytes);
    target = std::move(buffer);
}

void ensure_texel(gfx::device gpu, gfx::owned_handle<gfx::object_kind::texture>& target, gfx::pixel_format format,
                  bool array = false) {
    if (target.borrow().id() != 0)
        return;
    constexpr std::array<std::byte, 8> zero{};
    const auto texel = std::span{zero}.first(format == gfx::pixel_format::rgba16_float ? 8U : 4U);
    auto texture = gpu.create_texture(
        {.width = 1, .height = 1, .format = format, .usage = gfx::texture_usage::sampled, .is_array = array});
    gpu.upload_texture(texture.borrow(), {1, 1}, texel);
    target = std::move(texture);
}

const frame_pipeline& surface_pipeline(pass_context& context) {
    const auto& layout = context.targets.layout();
    frame_outputs outputs{layout, std::array{color}, true};
    auto& target = outputs.colors.front();
    target.blend = true;
    target.source_color = target.source_alpha = gfx::blend_factor::source_alpha;
    target.destination_color = target.destination_alpha = gfx::blend_factor::inverse_source_alpha;
    gfx::pipeline_desc desc{.streams = water_stream, .attributes = water_attribute};
    outputs.apply(desc);
    desc.depth =
        gfx::depth_attachment{.format = layout.describe(depth).format, .test = true, .comparison = gfx::compare::less};
    return context.pipeline({water_program, {}, water_slot_uniform}, desc);
}

} // namespace

void water_neutral_resources::ensure(gfx::device gpu) {
    ensure_texel(gpu, field, gfx::pixel_format::rgba16_float);
    ensure_texel(gpu, ocean, gfx::pixel_format::rgba16_float, true);
    ensure_texel(gpu, color, gfx::pixel_format::rgba8_unorm);
    if (linear_clamp.borrow().id() == 0)
        linear_clamp = gpu.create_sampler({.filter = gfx::sampler_filter::linear});
    if (point_clamp.borrow().id() == 0)
        point_clamp = gpu.create_sampler({});
}

void water_neutral_resources::abandon() noexcept {
    field.abandon();
    ocean.abandon();
    color.abandon();
    linear_clamp.abandon();
    point_clamp.abandon();
}

pass_access water_pass::access(const pass_context& context) const {
    const auto& images = context.frame.images;
    const std::span targets = context.targets.layout().key().output.samples > 1 ? ms_water_targets : water_targets;
    return {.reads = targets.first(images.environment.has_atmosphere ? 4U : 3U),
            .writes = targets.first(1),
            .active = images.water.queued};
}

void water_pass::ensure_buffers(gfx::device gpu, const water_images& water) {
    const auto planes = static_cast<uint32_t>(water.slots.size());
    if (planes > slot_capacity_) {
        constexpr uint32_t limit = UINT32_MAX / sizeof(water_slot);
        const auto next = std::max(planes, std::min(slot_capacity_, limit / 2) * 2);
        slots_ = gpu.create_buffer(next * sizeof(water_slot), gfx::buffer_usage::uniform);
        slot_capacity_ = next;
    }
    if (!water.quads.empty()) {
        ensure_indices(gpu, quad_indices_, quad_side);
        quads_.ensure(gpu, static_cast<uint32_t>(water.quads.size() / water_quad_vertices));
    }
    if (!water.grids.empty()) {
        ensure_indices(gpu, grid_indices_, grid_side);
        grids_.ensure(gpu, static_cast<uint32_t>(water.grids.size() / water_grid_vertices));
    }
}

void water_pass::prepare(pass_context& context) {
    pipeline_ = nullptr;
    const auto& water = context.frame.images.water;
    if (water.draws.empty())
        return;
    const auto gpu = context.renderer.gpu;
    neutral_.ensure(gpu);
    ensure_buffers(gpu, water);
    auto& targets = context.targets;
    framebuffer_ = targets.framebuffer(std::array{targets.attachment(color)}, targets.attachment(depth));
    pipeline_ = &surface_pipeline(context);
}

void water_pass::bind_shared_rows(pass_context& context) {
    if (pipeline_ == nullptr)
        return;
    auto& rigid = context.renderer.rigid;
    const auto& rows = rigid.bindings();
    const binding field{neutral_.field.borrow().id()};
    const binding point{rigid.point_sampler().id()};
    set_ = context.targets.resource_set(
        water_program, pipeline_->layout(0),
        std::array{field, binding{neutral_.linear_clamp.borrow().id()}, binding{neutral_.ocean.borrow().id()},
                   binding{rigid.linear_sampler().id()}, binding{context.targets.texture(depth_color).id()}, point,
                   binding{slots_.borrow().id(), 0, sizeof(water_slot)}, rows.shared(11), rows.shared(12),
                   rows.shared(13), field, point, rows.shared(7), rows.shared(8), rows.shared(0),
                   binding{neutral_.color.borrow().id()}, binding{neutral_.point_clamp.borrow().id()}});
}

void water_pass::record(pass_context& context) {
    // Managed counts queued planes as one scene draw whether or not the view reaches one.
    ++context.result.scene_draw_count;
    if (pipeline_ == nullptr)
        return;
    const auto& commands = context.commands;
    const auto& water = context.frame.images.water;
    upload(commands, slots_.borrow(), water.slots);
    if (!water.quads.empty())
        upload(commands, quads_.storage.borrow(), water.quads);
    if (!water.grids.empty())
        upload(commands, grids_.storage.borrow(), water.grids);

    commands.set_framebuffer(framebuffer_);
    std::optional<water_route> bound;
    for (const auto& draw : water.draws) {
        const bool quad = draw.route == water_route::quad;
        const auto offset = draw.plane * static_cast<uint32_t>(sizeof(water_slot));
        pipeline_->bind(commands, std::array{gfx::graphics_set_binding{0, set_, offset}});
        if (bound != draw.route) {
            commands.set_index_buffer((quad ? quad_indices_ : grid_indices_).borrow(), gfx::index_format::uint32);
            commands.set_vertex_buffer(0, (quad ? quads_ : grids_).storage.borrow());
            bound = draw.route;
        }
        commands.draw_indexed(index_count(quad ? quad_side : grid_side), 1, 0,
                              static_cast<int32_t>(draw.slice * (quad ? water_quad_vertices : water_grid_vertices)));
        ++context.result.recorded_draw_count;
    }
    ++context.result.recorded_pass_count;
}

void water_pass::abandon() noexcept {
    slots_.abandon();
    quads_.storage.abandon();
    grids_.storage.abandon();
    quad_indices_.abandon();
    grid_indices_.abandon();
    neutral_.abandon();
}

} // namespace khaoz::render
