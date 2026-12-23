#pragma once

#include "temporal_state.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>

namespace khaoz::render {

// The resolve, depth store and visibility uniforms of one resolving view, as managed packs them.
struct temporal_resolve_images {
    std::array<float, 64> resolve{};
    std::array<float, 4> depth_store{};
    bool active{};

    void pack(const temporal_frame& frame, const khaoz_render_frame_view& view, const khaoz_render_post_settings& post,
              const khaoz_render_temporal_resolve_settings& settings) noexcept;
    [[nodiscard]] bool readable() const noexcept;
    [[nodiscard]] bool upscales() const noexcept;
    // The form managed uploads when the record found no history to read.
    [[nodiscard]] std::array<float, 64> without_history() const noexcept;
    bool image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept;

  private:
    std::array<float, 16> projection_{};
};

struct temporal_uniform_images {
    std::array<float, 64> resolve;
    std::array<float, 4> visibility;
    bool readable;
};

// Validity and the certificate are final only at record, so the uploaded blocks are chosen there.
[[nodiscard]] temporal_uniform_images recorded_uniforms(const temporal_resolve_images& packed, bool history_valid,
                                                        const visibility_read& visibility) noexcept;

} // namespace khaoz::render
