#pragma once

#include "recording_pass.hpp"
#include "staged_buffer.hpp"
#include "textured_billboard_images.hpp"

#include <array>
#include <cstdint>
#include <map>
#include <vector>

namespace khaoz::render {

class textured_billboard_pass final : public recording_pass {
  public:
    textured_billboard_pass() : recording_pass(recording_slot::after_opaque, timing_group::transparents) {}

    [[nodiscard]] pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void bind_shared_rows(pass_context& context) override;
    void record(record_context& context) override;
    void publish() noexcept override;
    void discard() noexcept override;
    void abandon() noexcept override;

  private:
    struct draw_run {
        khaoz_render_textured_billboard_run run;
        gfx::texture_handle texture;
        gfx::set_handle set{};
    };

    void remove_unpublished(pass_context& context);

    staged_buffer vertices_{{sizeof(billboard_vertex), 256, gfx::buffer_usage::vertex}};
    staged_buffer uniforms_{{256, 2, gfx::buffer_usage::uniform}};
    std::array<const frame_pipeline*, 2> pipelines_{};
    gfx::framebuffer_handle framebuffer_;
    std::vector<draw_run> draws_;
    std::map<uint32_t, gfx::texture_handle> cached_textures_;
    std::map<uint32_t, gfx::texture_handle> new_textures_;
    std::vector<uint32_t> retired_keys_;
    std::vector<uint64_t> retired_images_;
};

} // namespace khaoz::render
