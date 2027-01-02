#pragma once

#include "canvas_images.hpp"
#include "canvas_plan.hpp"
#include "canvas_projection.hpp"
#include "canvas_uploads.hpp"
#include "render/program_table.hpp"

#include <map>
#include <thread>
#include <tuple>

namespace khaoz::render::canvas {

class state {
  public:
    state(gfx::device device, gfx::payload_kind format);
    void record(const khaoz_canvas_record_desc& desc, display_list display, khaoz_canvas_result& result,
                quad_mode mode = quad_mode::normal);
    [[nodiscard]] bool owned_by_caller() const noexcept { return owner_ == std::this_thread::get_id(); }
    void abandon() noexcept;

    resource_registry resources;
    program_table programs;

  private:
    enum class paint_program : uint8_t { original, short_path, compact };
    [[nodiscard]] gfx::pipeline_handle pipeline(const khaoz_gpu_framebuffer_info& shape,
                                                paint_program path = paint_program::original);

    gfx::device gpu_;
    std::thread::id owner_;
    plan plan_;
    std::vector<gpu::texture_sampling_extent> picture_extents_;
    gfx::owned_handle<gfx::object_kind::resource_layout> layout_;
    gfx::owned_handle<gfx::object_kind::buffer> view_;
    uploads uploads_;
    projection_cache projection_;
    images pictures_;
    layer_targets layers_;
    std::vector<layer_target> active_targets_;
    uint32_t pixel_limit_;
    std::vector<std::shared_ptr<const picture_set>> draw_sets_;
    std::map<std::tuple<uint32_t, uint32_t, paint_program>, gfx::owned_handle<gfx::object_kind::pipeline>> pipelines_;
};

} // namespace khaoz::render::canvas
