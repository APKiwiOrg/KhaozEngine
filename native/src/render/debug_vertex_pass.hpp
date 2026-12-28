#pragma once

#include "staged_buffer.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>

namespace khaoz::render {

enum class debug_vertex_route : uint8_t { depth_lines, display_fills };

class debug_vertex_pass final : public recording_pass {
  public:
    explicit debug_vertex_pass(debug_vertex_route route);

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(record_context& context) override;
    void publish() noexcept override;
    void discard() noexcept override;
    void abandon() noexcept override;

  private:
    [[nodiscard]] bool depth_tested() const noexcept { return route_ == debug_vertex_route::depth_lines; }
    [[nodiscard]] std::span<const std::byte> vertices(const packed_frame_images& images) const noexcept;

    debug_vertex_route route_;
    using view_projection = std::array<float, 16>;
    staged_buffer vertices_{{sizeof(khaoz_render_line_vertex), 256, gfx::buffer_usage::vertex}};
    staged_buffer uniform_{{sizeof(view_projection), 1, gfx::buffer_usage::uniform}};
    const frame_pipeline* pipeline_{};
    gfx::framebuffer_handle framebuffer_;
    gfx::set_handle set_;
};

} // namespace khaoz::render
