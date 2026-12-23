#pragma once

#include "frame_output_signature.hpp"
#include "khaoz/khaoz_render.h"

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>

namespace khaoz::render {

enum class post_filter : uint8_t { distortion, bloom, tone, sharpen, palette, edge, fxaa };

constexpr bool requests_color_grade(const khaoz_render_post_settings& post) noexcept {
    return (post.flags & KHAOZ_RENDER_POST_HDR) != 0 && post.grade_look_key != 0 && post.grade_strength > 0.0F &&
           post.grade_strength <= 1.0F;
}

struct post_hop {
    post_filter filter;
    frame_target source;
    frame_target destination;
};

class post_route {
  public:
    // resolve is set on the resolving view alone, which outlines ahead of its resolve and can sharpen after it.
    void prepare(const khaoz_render_post_settings& post, const khaoz_render_quality_settings& quality,
                 bool distortion = false, const khaoz_render_temporal_resolve_settings* resolve = nullptr) noexcept;
    [[nodiscard]] std::span<const post_hop> hops() const noexcept { return std::span{hops_}.first(count_); }
    [[nodiscard]] frame_target source() const noexcept { return source_; }
    [[nodiscard]] bool edge_flips_mrt() const noexcept { return edge_flips_mrt_; }
    [[nodiscard]] bool final_flips() const noexcept { return count_ % 2 == 0; }
    [[nodiscard]] bool outlines_before_resolve() const noexcept { return outlines_before_resolve_; }
    [[nodiscard]] bool runs(post_filter filter) const noexcept;

  private:
    void add(post_filter filter) noexcept;

    std::array<post_hop, 6> hops_{};
    std::size_t count_{};
    frame_target source_{frame_target::color};
    bool edge_flips_mrt_{};
    bool outlines_before_resolve_{};
};

struct bloom_filter_images {
    std::array<float, 4> bright{};
    std::array<float, 44> horizontal{};
    std::array<float, 44> vertical{};
    std::array<float, 4> composite{};

    void pack(uint32_t width, uint32_t height, const khaoz_render_post_settings& post) noexcept;
};

constexpr uint32_t bloom_extent(uint32_t full) noexcept { return full == 0 ? 1u : full / 2u + full % 2u; }

struct post_filter_images {
    post_route route;
    bloom_filter_images bloom;
    std::array<float, KHAOZ_RENDER_MAX_PALETTE_ENTRIES * 4 + 4> palette{};
    std::array<float, 4> fxaa{};
    std::array<float, 4> sharpen{};

    void pack(const khaoz_render_frame_view& view, const khaoz_render_post_settings& post,
              const khaoz_render_quality_settings& quality, std::span<const std::byte> colors, bool distortion = false,
              const khaoz_render_temporal_resolve_settings* resolve = nullptr) noexcept;
    bool image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept;
};

} // namespace khaoz::render
