#pragma once

#include "canvas_images.hpp"
#include "canvas_plan.hpp"
#include "render/program_table.hpp"
#include "render/staged_buffer.hpp"

#include <map>
#include <thread>

namespace khaoz::render::canvas {

class state {
  public:
    state(gfx::device device, gfx::payload_kind format);
    void record(const khaoz_canvas_record_desc& desc, khaoz_canvas_result& result);
    [[nodiscard]] bool owned_by_caller() const noexcept { return owner_ == std::this_thread::get_id(); }
    void abandon() noexcept;

    resource_registry resources;
    program_table programs;

  private:
    [[nodiscard]] gfx::pipeline_handle pipeline(const khaoz_gpu_framebuffer_info& shape);
    void resize_inputs(std::span<const instance> instances, std::span<const khaoz_canvas_fill> fills,
                       std::span<const clip> clips);

    gfx::device gpu_;
    std::thread::id owner_;
    plan plan_;
    gfx::owned_handle<gfx::object_kind::resource_layout> layout_;
    staged_buffer instances_;
    staged_buffer fills_;
    staged_buffer clips_;
    images pictures_;
    layer_targets layers_;
    std::vector<layer_target> active_targets_;
    uint32_t pixel_limit_;
    std::vector<gfx::set_handle> draw_sets_;
    gfx::owned_handle<gfx::object_kind::buffer> view_;
    gfx::owned_handle<gfx::object_kind::resource_set> set_;
    std::map<std::pair<uint32_t, uint32_t>, gfx::owned_handle<gfx::object_kind::pipeline>> pipelines_;
};

} // namespace khaoz::render::canvas
