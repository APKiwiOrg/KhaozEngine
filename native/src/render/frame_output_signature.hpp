#pragma once

#include "gfx/types.hpp"

#include <compare>
#include <string_view>

namespace khaoz::render {

enum class frame_target : uint8_t {
    color,
    normal,
    depth_color,
    depth,
    motion,
    lit_visibility,
    ambient,
    ping_a,
    ping_b,
    host,
    count
};

inline constexpr auto frame_target_count = static_cast<size_t>(frame_target::count);

struct frame_output_signature {
    gfx::pixel_format color{gfx::pixel_format::rgba16_float};
    gfx::pixel_format depth{gfx::pixel_format::d32_float_s8_uint};
    uint32_t samples{1};
    bool motion{};
    bool lit_visibility{};
    bool ambient{};

    auto operator<=>(const frame_output_signature&) const = default;

    // The bundled model variant whose outputs match these attachments.
    [[nodiscard]] std::string_view model_variant() const noexcept;
};

struct frame_target_key {
    uint32_t width;
    uint32_t height;
    frame_output_signature output;
    bool mip_downsample{};
    bool bloom{};

    bool operator==(const frame_target_key&) const = default;
};

class frame_target_layout {
  public:
    static constexpr size_t max_color_count = 6;

    explicit frame_target_layout(frame_target_key key);

    [[nodiscard]] const frame_target_key& key() const noexcept { return key_; }
    [[nodiscard]] std::span<const frame_target> opaque_colors() const noexcept {
        return std::span{colors_}.first(color_count_);
    }
    [[nodiscard]] gfx::texture_desc describe(frame_target target) const;
    [[nodiscard]] gfx::texture_desc describe_resolved(frame_target target) const;

  private:
    [[nodiscard]] gfx::texture_desc describe(frame_target target, uint32_t samples) const;

    frame_target_key key_;
    std::array<frame_target, max_color_count> colors_;
    size_t color_count_{3};
};

} // namespace khaoz::render
