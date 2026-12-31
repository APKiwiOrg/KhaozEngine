#include "canvas_state.hpp"

#include "render/gfx/error.hpp"
#include "render/gfx/recorder.hpp"

namespace khaoz::render::canvas {
namespace {

constexpr auto graphics = gfx::shader_stage::vertex | gfx::shader_stage::fragment;
constexpr std::array layout_elements{gfx::layout_element{gfx::resource_kind::structured_read, graphics},
                                     gfx::layout_element{gfx::resource_kind::uniform_buffer, graphics}};

} // namespace

state::state(gfx::device device, gfx::payload_kind format)
    : resources(device), programs(device, resources, format), gpu_(device), owner_(std::this_thread::get_id()),
      layout_(gpu_.create_layout(layout_elements)),
      instances_({sizeof(instance), 64, gfx::buffer_usage::structured_read}),
      view_(gpu_.create_buffer(sizeof(view), gfx::buffer_usage::uniform)) {}

gfx::pipeline_handle state::pipeline(const khaoz_gpu_framebuffer_info& shape) {
    const auto key = std::pair{shape.color_formats[0], shape.depth_format};
    if (const auto found = pipelines_.find(key); found != pipelines_.end())
        return found->second.borrow();

    constexpr char name[] = "canvas";
    const khaoz_render_program_key program_key{name, nullptr, sizeof(name) - 1, 0};
    khaoz_render_program_refusal failure{};
    resource_token program{};
    if (programs.resolve(&program_key, program, failure) != KHAOZ_OK)
        throw input_failure{KHAOZ_CANVAS_REASON_PROGRAM};
    const auto native_program = resources.borrow<gfx::object_kind::program>(program);
    if (!native_program.id())
        throw input_failure{KHAOZ_CANVAS_REASON_PROGRAM};

    const std::array colors{gfx::color_attachment{static_cast<gfx::pixel_format>(key.first), true,
                                                  gfx::blend_factor::one, gfx::blend_factor::inverse_source_alpha,
                                                  gfx::blend_operation::add, gfx::blend_factor::one,
                                                  gfx::blend_factor::inverse_source_alpha}};
    const std::array layouts{layout_.borrow()};
    gfx::pipeline_desc desc{.program = native_program, .layouts = layouts, .colors = colors};
    if (key.second != UINT32_MAX)
        desc.depth = gfx::depth_attachment{static_cast<gfx::pixel_format>(key.second)};
    return pipelines_.emplace(key, gpu_.create_pipeline(desc)).first->second.borrow();
}

void state::resize_instances(size_t count) {
    if (instances_.held() && instances_.capacity() >= count)
        return;
    static_cast<void>(instances_.reserve(gpu_, count));
    try {
        const auto bytes = static_cast<uint32_t>(instances_.capacity() * sizeof(instance));
        const std::array bindings{gfx::resource_binding{instances_.buffer().id(), 0, bytes},
                                  gfx::resource_binding{view_.borrow().id(), 0, sizeof(view)}};
        set_ = gpu_.create_set(layout_.borrow(), bindings);
        instances_.publish();
    } catch (...) {
        instances_.discard();
        throw;
    }
}

void state::record(const khaoz_canvas_record_desc& desc, khaoz_canvas_result& result) {
    plan_.read({desc.rows, desc.row_count});
    const gfx::recorder commands{gpu_.borrow(), gfx::command_handle{desc.commands}};
    commands.require_recording();
    khaoz_gpu_framebuffer_info shape{};
    shape.size = sizeof(shape);
    shape.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    khaoz_gpu_refusal error{};
    const auto describe = khaoz_gpu_framebuffer_describe(gpu_.borrow().id(), desc.framebuffer, &shape, &error);
    if (describe != KHAOZ_OK)
        throw gfx::error{gfx::operation::set_framebuffer, describe, error};
    if (shape.color_count != 1 || shape.sample_count != 1)
        throw input_failure{KHAOZ_CANVAS_REASON_TARGET};

    const auto instances = plan_.instances();
    if (instances.empty())
        return;
    const auto screen = pipeline(shape);
    resize_instances(instances.size());
    const view projection{2.0F / static_cast<float>(desc.width), 2.0F / static_cast<float>(desc.height), 0, 0};
    commands.update_buffer(instances_.buffer(), 0, std::as_bytes(instances));
    commands.update_buffer(view_.borrow(), 0, std::as_bytes(std::span{&projection, 1}));

    const gfx::framebuffer_handle target{desc.framebuffer};
    commands.set_framebuffer(target);
    commands.set_full_scissor();
    commands.set_pipeline(screen);
    commands.set_resource_set(0, set_.borrow());
    commands.draw(6, static_cast<uint32_t>(instances.size()));
    commands.set_framebuffer(target);
    result.draws = 1;
}

void state::abandon() noexcept {
    instances_.abandon();
    layout_.abandon();
    view_.abandon();
    set_.abandon();
    for (auto& [key, pipeline] : pipelines_)
        pipeline.abandon();
    resources.abandon();
}

} // namespace khaoz::render::canvas
