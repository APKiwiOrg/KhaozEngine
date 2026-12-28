#pragma once

#include "recording_pass.hpp"
#include "staged_buffer.hpp"

#include <cstdint>
#include <map>
#include <vector>

namespace khaoz::render {

class particle_pass final : public recording_pass {
  public:
    particle_pass() : recording_pass(recording_slot::after_opaque, timing_group::transparents) {}
    [[nodiscard]] pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void bind_shared_rows(pass_context& context) override;
    void record(record_context& context) override;
    void publish() noexcept override;
    void discard() noexcept override;
    void abandon() noexcept override;

  private:
    staged_buffer instances_{{sizeof(particle_images::instance), 64, gfx::buffer_usage::vertex}};
    staged_buffer uniform_{{sizeof(particle_images::frame), 1, gfx::buffer_usage::uniform}};
    const frame_pipeline* pipeline_{};
    gfx::framebuffer_handle framebuffer_{};
    std::vector<gfx::set_handle> sets_;
    std::map<uint32_t, gfx::texture_handle> cached_textures_;
    std::map<uint32_t, gfx::texture_handle> new_textures_;
    std::vector<uint32_t> retired_keys_;
    std::vector<uint64_t> retired_images_;

    void remove_unpublished(pass_context& context);
    [[nodiscard]] gfx::texture_handle texture_for(pass_context& context, uint32_t key);
};

} // namespace khaoz::render
