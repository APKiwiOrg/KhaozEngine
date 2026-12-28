#pragma once

#include "staged_buffer.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>

namespace khaoz::render {

enum class effect_route : uint8_t { display_billboard, beam, trail };

class fogged_effect_pass final : public recording_pass {
  public:
    explicit fogged_effect_pass(effect_route route);
    [[nodiscard]] pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void bind_shared_rows(pass_context& context) override;
    void record(record_context& context) override;
    void publish() noexcept override;
    void discard() noexcept override;
    void abandon() noexcept override;

  private:
    struct batches {
        std::span<const std::byte> vertex_bytes;
        uint32_t additive;
        uint32_t alpha;
    };

    [[nodiscard]] batches vertices(const packed_frame_images& images) const noexcept;

    effect_route route_;
    staged_buffer vertices_;
    std::array<staged_buffer, 2> uniforms_;
    std::array<const frame_pipeline*, 2> pipelines_{};
    std::array<gfx::set_handle, 2> sets_{};
    gfx::framebuffer_handle framebuffer_;
};

} // namespace khaoz::render
