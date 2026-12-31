#pragma once

#include "canvas_quads.hpp"
#include "canvas_scope.hpp"
#include "gpu/recording_lifetime.hpp"
#include "render/staged_buffer.hpp"

namespace khaoz::render::canvas {

struct upload_rows {
    std::span<const instance> instances;
    std::span<const khaoz_canvas_fill> fills;
    std::span<const clip> clips;
    std::span<const quad> quads;
};

class uploads {
  public:
    uploads(gfx::device gpu, gfx::layout_handle layout, gfx::buffer_handle view, uint32_t view_bytes)
        : gpu_(gpu), layout_(layout), view_(view), view_bytes_(view_bytes) {}

    [[nodiscard]] gfx::set_handle write(gfx::command_handle commands, const upload_rows& rows,
                                        const gpu::recording_lifetime_info& lifetime);
    void abandon() noexcept;

  private:
    struct slot {
        staged_buffer instances{{sizeof(instance), 64, gfx::buffer_usage::structured_read}};
        staged_buffer fills{{sizeof(khaoz_canvas_fill), 8, gfx::buffer_usage::structured_read}};
        staged_buffer clips{{sizeof(clip), 32, gfx::buffer_usage::structured_read}};
        staged_buffer quads{{sizeof(quad), 64, gfx::buffer_usage::structured_read}};
        gfx::owned_handle<gfx::object_kind::resource_set> set;
        std::weak_ptr<const void> recording;
    };

    void reserve(slot& storage, const upload_rows& rows);

    gfx::device gpu_;
    gfx::layout_handle layout_;
    gfx::buffer_handle view_;
    uint32_t view_bytes_;
    std::vector<slot> slots_;
};

} // namespace khaoz::render::canvas
