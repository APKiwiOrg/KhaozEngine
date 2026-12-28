#include "water_pass.hpp"

#include "directional_shadow_pass.hpp"
#include "p4_environment_passes.hpp"
#include "p4_output_passes.hpp"
#include "renderer_state.hpp"
#include "water_column_copy.hpp"

#include <algorithm>
#include <iterator>

namespace khaoz::render {
namespace {

using binding = gfx::resource_binding;
using enum frame_target;

// The parts that come and go stand at the ends, so every frame reads one run of the list.
constexpr std::array water_targets{
    atmosphere_sky_view_target[0], recording_target{color}, recording_target{depth},
    recording_target{depth_color}, water_column_color,      directional_shadow_target[0]};
constexpr std::array ms_water_targets{water_targets[0], ms_scene_color,   water_targets[2],
                                      water_targets[3], water_targets[4], water_targets[5]};
constexpr std::array point_stream{gfx::vertex_stream{sizeof(frame_vec3)}};
constexpr std::array point_attributes{gfx::vertex_attribute{0, 0, gfx::vertex_format::float3}};
constexpr std::array model_stream{gfx::vertex_stream{64}};
constexpr std::array ring_stream{gfx::vertex_stream{sizeof(water_clipmap_vertex)}};
constexpr std::array ring_attributes{
    gfx::vertex_attribute{0, offsetof(water_clipmap_vertex, position), gfx::vertex_format::float3},
    gfx::vertex_attribute{0, offsetof(water_clipmap_vertex, coarse), gfx::vertex_format::float2},
    gfx::vertex_attribute{0, offsetof(water_clipmap_vertex, cell), gfx::vertex_format::float1},
    gfx::vertex_attribute{0, offsetof(water_clipmap_vertex, morph), gfx::vertex_format::float1}};
constexpr std::array water_slot_uniform{dynamic_uniform{0, 6}};
constexpr std::array bounded_uniforms{water_slot_uniform[0], dynamic_uniform{1, 0}};
constexpr std::size_t optics_row = 10;
constexpr std::size_t bounded_program = 4;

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

const frame_pipeline& water_pipeline(pass_context& context, std::string_view program, gfx::pipeline_desc desc,
                                     std::span<const dynamic_uniform> dynamic = water_slot_uniform) {
    const auto& layout = context.targets.layout();
    frame_outputs outputs{layout, std::array{color}, true};
    auto& target = outputs.colors.front();
    target.blend = true;
    target.source_color = target.source_alpha = gfx::blend_factor::source_alpha;
    target.destination_color = target.destination_alpha = gfx::blend_factor::inverse_source_alpha;
    outputs.apply(desc);
    desc.depth =
        gfx::depth_attachment{.format = layout.describe(depth).format, .test = true, .comparison = gfx::compare::less};
    return context.pipeline({program, {}, dynamic}, desc);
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
    // A view without water lets go of the fields the last one read.
    if (!images.water.queued)
        return {.active = !recorded_fields_.empty()};
    const std::span targets = context.targets.layout().key().output.samples > 1 ? ms_water_targets : water_targets;
    const std::size_t first = images.environment.has_atmosphere ? 0 : 1;
    std::size_t last = targets.size();
    if (images.water.column_planes == 0)
        last -= 2;
    else if (!has_directional_shadow(context.frame.shadow))
        --last;
    return {.reads = targets.subspan(first, last - first), .writes = targets.subspan(1, 1)};
}

void water_pass::ensure_buffers(pass_context& context, const water_images& water) {
    const auto gpu = context.renderer.gpu;
    slots_.reserve(context, water.slots.size());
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
    for (auto& program : programs_)
        program.pipeline = nullptr;
    const auto& water = context.frame.images.water;
    if (water.draws_nothing())
        return;
    const auto gpu = context.renderer.gpu;
    neutral_.ensure(gpu);
    ensure_buffers(context, water);
    clipmap_.prepare(gpu, water);
    auto& targets = context.targets;
    framebuffer_ = targets.framebuffer(std::array{targets.attachment(color)}, targets.attachment(depth));
    for (const auto& draw : water.draws) {
        auto& program = programs_.at(program_of(draw));
        if (program.pipeline != nullptr)
            continue;
        gfx::pipeline_desc desc{.streams = point_stream, .attributes = point_attributes};
        if (draw.route == water_route::clipmap)
            desc = {.streams = ring_stream, .attributes = ring_attributes};
        program.pipeline = &water_pipeline(context, program.id, desc);
    }
    if (water.bounded.meshes.empty())
        return;
    bounded_.reserve(context);
    auto& program = programs_[bounded_program];
    program.pipeline = &water_pipeline(context, program.id, {.streams = model_stream, .attributes = point_attributes},
                                       bounded_uniforms);
}

// The set of a field, a domain or a sea the view no longer reads would keep it alive.
void water_pass::read_fields(pass_context& context) {
    const auto& water = context.frame.images.water;
    const auto& live = context.renderer.assets.water_fields();
    fields_.clear();
    if (const auto bathymetry = live.find(KHAOZ_ASSETS_WATER_BATHYMETRY, water.bathymetry_key))
        fields_.push_back(bathymetry->texels.id());
    for (const auto key : water.optics_keys)
        if (const auto optics = live.find(KHAOZ_ASSETS_WATER_OPTICS, key))
            fields_.push_back(optics->texels.id());
    for (const auto key : water.bounded.meshes)
        if (const auto mesh = context.renderer.assets.mesh_for_packet(key); mesh && mesh->water_domain.resource != 0)
            fields_.push_back(mesh->water_domain.resource);
    // A view without an ocean keeps the last one.
    const auto sea = water.ocean.wanted ? ocean_.map() : ocean_.recorded_map().texture;
    if (sea.id() != 0)
        fields_.push_back(sea.id());

    std::ranges::sort(fields_);
    const auto repeated = std::ranges::unique(fields_);
    fields_.erase(repeated.begin(), repeated.end());

    std::vector<uint64_t> unread;
    std::ranges::set_difference(recorded_fields_, fields_, std::back_inserter(unread));
    if (!unread.empty())
        context.targets.passes().release_sets_naming(unread);
}

water_pass::set_rows water_pass::shared_rows(const pass_context& context) const {
    const auto& water = context.frame.images.water;
    auto& rigid = context.renderer.rigid;
    const auto& rows = rigid.bindings();
    const auto bathymetry =
        context.renderer.assets.water_fields().find(KHAOZ_ASSETS_WATER_BATHYMETRY, water.bathymetry_key);
    const binding field{neutral_.field.borrow().id()};
    const binding point{rigid.point_sampler().id()};
    const auto scene_color = water.column_planes != 0 ? copied_scene_color(context) : neutral_.color.borrow();
    const auto ocean = water.ocean.wanted ? ocean_.map() : neutral_.ocean.borrow();
    return {bathymetry ? binding{bathymetry->texels.id()} : field,
            binding{neutral_.linear_clamp.borrow().id()},
            binding{ocean.id()},
            binding{rigid.linear_sampler().id()},
            binding{context.targets.texture(depth_color).id()},
            point,
            binding{slots_.buffer().id(), 0, sizeof(water_slot)},
            rows.shared(11),
            rows.shared(12),
            rows.shared(13),
            field,
            point,
            rows.shared(7),
            rows.shared(8),
            rows.shared(0),
            binding{scene_color.id()},
            binding{neutral_.point_clamp.borrow().id()}};
}

void water_pass::bind_shared_rows(pass_context& context) {
    read_fields(context);
    sets_.clear();
    const auto& water = context.frame.images.water;
    if (water.draws_nothing())
        return;
    auto rows = shared_rows(context);
    const auto unbound = rows.at(optics_row);
    // The set of a program or a field that sits this frame out would keep a replaced buffer or image alive.
    for (const auto& program : programs_)
        for (std::size_t row = 0; row < rows.size(); ++row)
            if (row != optics_row)
                context.targets.passes().release_sets_without(program.id, rows.at(row).resource);
    for (const auto& draw : water.draws) {
        const auto optics = context.renderer.assets.water_fields().find(KHAOZ_ASSETS_WATER_OPTICS, draw.optics_key);
        if (draw.optics_key != 0 && !optics) {
            sets_.emplace_back();
            continue;
        }
        rows.at(optics_row) = optics ? binding{optics->texels.id()} : unbound;
        const auto& program = programs_.at(program_of(draw));
        // Slot zero has no field. A field keeps the slot of its token, so its sets outlive changes to the others.
        const auto slot = optics ? static_cast<uint32_t>(optics->token) : 0U;
        sets_.push_back(context.targets.passes().resource_set(program.id, program.pipeline->layout(0), rows, slot));
    }
    if (water.bounded.meshes.empty())
        return;
    rows.at(optics_row) = unbound;
    const auto& program = programs_[bounded_program];
    bounded_set_ = context.targets.passes().resource_set(program.id, program.pipeline->layout(0), rows);
    bounded_.bind(context, program.pipeline->layout(1));
}

void water_pass::bind_geometry(const gfx::recorder& commands, water_route route) const {
    if (route == water_route::clipmap) {
        clipmap_.bind(commands);
        return;
    }
    const bool quad = route == water_route::quad;
    commands.set_index_buffer((quad ? quad_indices_ : grid_indices_).borrow(), gfx::index_format::uint32);
    commands.set_vertex_buffer(0, (quad ? quads_ : grids_).storage.borrow());
}

void water_pass::draw_geometry(const gfx::recorder& commands, const water_images& water, const water_draw& draw) const {
    if (draw.route == water_route::clipmap) {
        clipmap_.draw(commands, draw.plane, water.clipmaps[draw.slice]);
        return;
    }
    const bool quad = draw.route == water_route::quad;
    commands.draw_indexed(index_count(quad ? quad_side : grid_side), 1, 0,
                          static_cast<int32_t>(draw.slice * (quad ? water_quad_vertices : water_grid_vertices)));
}

void water_pass::record(pass_context& context) {
    const auto& water = context.frame.images.water;
    if (!water.queued)
        return;
    // Managed counts queued planes as one scene draw whether or not the view reaches one.
    const auto planes = static_cast<uint32_t>(water.plane_count());
    context.result.scene_draw_count += planes != 0 ? 1U : 0U;
    clipmap_.record_uploads(context);
    const auto& commands = context.commands;
    if (water.draws_nothing())
        return;
    upload(commands, slots_.buffer(), water.slots);
    context.diagnostics.keep_upload(KHAOZ_RENDER_DIAGNOSTIC_WATER_SLOTS, std::as_bytes(std::span{water.slots}));
    if (!water.bounded.meshes.empty())
        bounded_.upload_transforms(context);
    if (!water.quads.empty())
        upload(commands, quads_.storage.borrow(), water.quads);
    if (!water.grids.empty())
        upload(commands, grids_.storage.borrow(), water.grids);

    commands.set_framebuffer(framebuffer_);
    std::optional<water_route> bound;
    for (std::size_t i = 0; i < water.draws.size(); ++i) {
        const auto& draw = water.draws[i];
        const auto set = sets_.at(i);
        if (set.id() == 0)
            continue;
        const auto offset = draw.plane * static_cast<uint32_t>(sizeof(water_slot));
        programs_.at(program_of(draw)).pipeline->bind(commands, std::array{gfx::graphics_set_binding{0, set, offset}});
        if (bound != draw.route) {
            bind_geometry(commands, draw.route);
            bound = draw.route;
        }
        draw_geometry(commands, water, draw);
        ++context.result.recorded_draw_count;
    }
    if (!water.bounded.meshes.empty())
        bounded_.draw(context, *programs_[bounded_program].pipeline, bounded_set_, planes);
    ++context.result.recorded_pass_count;
}

void water_pass::publish() noexcept {
    recorded_fields_.swap(fields_);
    slots_.publish();
    bounded_.publish();
    clipmap_.publish();
}

void water_pass::discard() noexcept {
    slots_.discard();
    bounded_.discard();
    clipmap_.discard();
}

void water_pass::abandon() noexcept {
    slots_.abandon();
    bounded_.abandon();
    quads_.storage.abandon();
    grids_.storage.abandon();
    quad_indices_.abandon();
    grid_indices_.abandon();
    clipmap_.abandon();
    neutral_.abandon();
}

} // namespace khaoz::render
