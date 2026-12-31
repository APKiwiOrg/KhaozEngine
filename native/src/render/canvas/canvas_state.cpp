#include "canvas_state.hpp"

#include "common/fp_scope.hpp"
#include "render/gfx/error.hpp"
#include "render/gfx/gpu_call.hpp"
#include "render/gfx/recorder.hpp"

#include <algorithm>
#include <cstdlib>

namespace khaoz::render::canvas {
namespace {

constexpr auto graphics = gfx::shader_stage::vertex | gfx::shader_stage::fragment;
constexpr std::array layout_elements{
    gfx::layout_element{gfx::resource_kind::structured_read, graphics},
    gfx::layout_element{gfx::resource_kind::uniform_buffer, graphics},
    gfx::layout_element{gfx::resource_kind::structured_read, graphics},
    gfx::layout_element{gfx::resource_kind::structured_read, graphics},
    gfx::layout_element{gfx::resource_kind::structured_read, gfx::shader_stage::vertex}};

uint32_t layer_pixel_limit(gfx::device_handle device) {
    khaoz_gpu_device_info_v3 info{};
    info.size = sizeof(info);
    info.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    gfx::detail::checked(gfx::operation::describe_device, khaoz_gpu_device_describe_v3, device.id(), &info);
    return info.legacy.max_render_texture_dimension;
}

struct release_draw_sets {
    std::vector<std::shared_ptr<const picture_set>>& sets;
    ~release_draw_sets() { sets.clear(); }
};

} // namespace

state::state(gfx::device device, gfx::payload_kind format)
    : resources(device), programs(device, resources, format), gpu_(device), owner_(std::this_thread::get_id()),
      layout_(gpu_.create_layout(layout_elements)), view_(gpu_.create_buffer(sizeof(view), gfx::buffer_usage::uniform)),
      uploads_(gpu_, layout_.borrow(), view_.borrow(), sizeof(view)), pictures_(gpu_), layers_(gpu_),
      pixel_limit_(layer_pixel_limit(gpu_.borrow())) {}

gfx::pipeline_handle state::pipeline(const khaoz_gpu_framebuffer_info& shape, paint_program path) {
    const auto key = std::tuple{shape.color_formats[0], shape.depth_format, path};
    if (const auto found = pipelines_.find(key); found != pipelines_.end())
        return found->second.borrow();

    constexpr char name[] = "canvas";
    constexpr std::array<std::string_view, 3> variants{"", "short", "compact"};
    const auto variant = variants[static_cast<size_t>(path)];
    const khaoz_render_program_key program_key{name, variant.data(), sizeof(name) - 1,
                                               static_cast<uint32_t>(variant.size())};
    khaoz_render_program_refusal failure{};
    resource_token program{};
    if (programs.resolve(&program_key, program, failure) != KHAOZ_OK)
        throw input_failure{KHAOZ_CANVAS_REASON_PROGRAM};
    const auto native_program = resources.borrow<gfx::object_kind::program>(program);
    if (!native_program.id())
        throw input_failure{KHAOZ_CANVAS_REASON_PROGRAM};

    const std::array colors{gfx::color_attachment{static_cast<gfx::pixel_format>(shape.color_formats[0]), true,
                                                  gfx::blend_factor::one, gfx::blend_factor::inverse_source_alpha,
                                                  gfx::blend_operation::add, gfx::blend_factor::one,
                                                  gfx::blend_factor::inverse_source_alpha}};
    const std::array layouts{layout_.borrow(), pictures_.layout()};
    gfx::pipeline_desc desc{.program = native_program, .layouts = layouts, .colors = colors};
    if (shape.depth_format != UINT32_MAX)
        desc.depth = gfx::depth_attachment{static_cast<gfx::pixel_format>(shape.depth_format)};
    return pipelines_.emplace(key, gpu_.create_pipeline(desc)).first->second.borrow();
}

void state::record(const khaoz_canvas_record_desc& desc, khaoz_canvas_result& result, quad_mode mode) {
    picture_extents_.clear();
    const auto* whole = std::getenv("KHAOZ_CANVAS_PROBE_WHOLE");
    if (mode == quad_mode::normal && !(whole && *whole == '3')) {
        picture_extents_.reserve(desc.picture_count);
        for (const auto& picture : std::span{desc.pictures, desc.picture_count})
            picture_extents_.push_back(pictures_.extent(picture.texture));
    }
    const display_list display{{desc.rows, desc.row_count},
                               {desc.fills, desc.fill_count},
                               {desc.pictures, desc.picture_count},
                               {desc.width, desc.height},
                               pixel_limit_,
                               {{desc.texts, desc.text_count}, {desc.units, desc.unit_count}},
                               picture_extents_};
    plan_.read(display, mode);
    const auto picture_rows = plan_.picture_rows();
    for (size_t i = 0; i < picture_rows.size(); ++i)
        pictures_.require_live(display.pictures[i], picture_rows[i]);
    const gfx::command_handle list{desc.commands};
    const gfx::recorder commands{gpu_.borrow(), list};
    commands.require_recording();
    const auto lifetime = gpu::recording_lifetime({.owner = gpu_.borrow().id(), .commands = list.id()});
    khaoz_gpu_framebuffer_info shape{};
    shape.size = sizeof(shape);
    shape.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    khaoz_gpu_refusal error{};
    const auto describe = khaoz_gpu_framebuffer_describe(gpu_.borrow().id(), desc.framebuffer, &shape, &error);
    if (describe != KHAOZ_OK)
        throw gfx::error{gfx::operation::set_framebuffer, describe, error};
    if (shape.color_count != 1 || shape.sample_count != 1)
        throw input_failure{KHAOZ_CANVAS_REASON_TARGET};

    layers_.begin(pictures_, lifetime);
    result.layer_pool_bytes = layers_.bytes();
    auto& letters = plan_.letters();
    letters.retire(layers_.recording());
    letters.upload(gpu_);
    const auto pages = letters.use();
    result.letter_page_bytes = pages.bytes;
    result.letter_pages = pages.pages;
    result.letter_pages_over_limit = pages.over_limit;
    const auto instances = plan_.instances();
    const auto quads = plan_.quads();
    if (quads.empty())
        return;
    const auto screen = pipeline(shape);
    const auto execution = plan_.execution();
    const auto targets = plan_.targets();
    const auto format = layer_format(static_cast<gfx::pixel_format>(shape.color_formats[0]));
    const auto runs = plan_.runs();
    const bool use_short = mode == quad_mode::normal && programs.graphics_bindings("canvas", "short") &&
                           std::ranges::any_of(runs, [](const run& batch) { return batch.short_path; });
    const bool use_compact = !std::getenv("KHAOZ_CANVAS_PROBE_NO_COMPACT") && use_short &&
                             programs.graphics_bindings("canvas", "compact") &&
                             std::ranges::any_of(runs, [](const run& batch) { return batch.compact_path; });
    const auto screen_short = use_short ? pipeline(shape, paint_program::short_path) : screen;
    const auto screen_compact = use_compact ? pipeline(shape, paint_program::compact) : screen_short;
    gfx::pipeline_handle offscreen{};
    gfx::pipeline_handle offscreen_short{};
    gfx::pipeline_handle offscreen_compact{};
    if (execution.size() > 1) {
        khaoz_gpu_framebuffer_info layer_shape{};
        layer_shape.color_formats[0] = gfx::detail::value(format);
        layer_shape.depth_format = UINT32_MAX;
        offscreen = pipeline(layer_shape);
        offscreen_short = use_short ? pipeline(layer_shape, paint_program::short_path) : offscreen;
        offscreen_compact = use_compact ? pipeline(layer_shape, paint_program::compact) : offscreen_short;
    }
    active_targets_.resize(targets.size());
    for (const auto index : execution)
        if (index != 0)
            active_targets_[index] = layers_.acquire(layer_capacity(targets[index].size, pixel_limit_), format);
    const release_draw_sets release{draw_sets_};
    draw_sets_.reserve(runs.size());
    for (const auto& batch : runs) {
        auto image = batch.image;
        if (image.layer != 0) {
            image.texture = active_targets_[image.layer].picture.id();
            image.layer = 0;
        }
        if (image.letters != 0) {
            image.mask = letters.picture(image.letters - 1).id();
            image.letters = 0;
        }
        draw_sets_.push_back(pictures_.prepare(image, batch.first_image_row));
    }
    const auto inputs = uploads_.write(
        list, {.instances = instances, .fills = display.fills, .clips = plan_.clips(), .quads = quads}, lifetime);
    const gfx::framebuffer_handle host{desc.framebuffer};
    const khaoz::fp::FpScope fp;
    for (const auto index : execution) {
        const auto& target = targets[index];
        const bool layer = index != 0;
        const auto extent = layer ? active_targets_[index].extent : target.size;
        // Rewriting a uniform already read by the list ends the active pass for a copy.
        if (!projection_.matches(extent, lifetime.token)) {
            const view projection{2.0F / static_cast<float>(extent.width), 2.0F / static_cast<float>(extent.height)};
            commands.update_buffer(view_.borrow(), 0, std::as_bytes(std::span{&projection, 1}));
            projection_.written(extent, lifetime.token);
        }
        commands.set_framebuffer(layer ? active_targets_[index].framebuffer : host);
        if (layer) {
            commands.set_scissor(0, {0, 0, target.size.width, target.size.height});
            commands.clear_color(0, {});
        } else {
            commands.set_full_scissor();
        }
        const auto exact = layer ? offscreen : screen;
        const auto quick = layer ? offscreen_short : screen_short;
        const auto compact = layer ? offscreen_compact : screen_compact;
        gfx::pipeline_handle bound{};
        for (auto draw_index = target.first_run; draw_index < target.end_run; ++draw_index) {
            const auto& batch = runs[draw_index];
            if (batch.quad_count == 0)
                continue;
            const auto selected = batch.compact_path ? compact : (batch.short_path ? quick : exact);
            if (bound.id() != selected.id()) {
                commands.set_pipeline(selected);
                commands.set_resource_set(0, inputs);
                bound = selected;
            }
            commands.set_resource_set(1, draw_sets_[draw_index]->borrow());
            // Slang rebases instance IDs on Metal. Vertex IDs carry the draw's absolute quad offset.
            constexpr uint32_t vertices_per_quad = 6;
            commands.draw(vertices_per_quad * batch.quad_count, 1, vertices_per_quad * batch.first_quad);
            ++result.draws;
        }
    }
    commands.set_framebuffer(host);
    result.layers = static_cast<uint32_t>(execution.size() - 1);
    result.layer_pool_bytes = layers_.bytes();
}

void state::abandon() noexcept {
    uploads_.abandon();
    pictures_.abandon();
    layers_.abandon();
    plan_.letters().abandon();
    layout_.abandon();
    view_.abandon();
    for (auto& [key, pipeline] : pipelines_)
        pipeline.abandon();
    resources.abandon();
}

} // namespace khaoz::render::canvas
