#pragma once

#include "khaoz/khaoz_render.h"

#include <array>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <unordered_map>
#include <vector>

namespace khaoz::render {

struct frame_packet;
struct prepared_frame;

struct temporal_latch {
    khaoz_render_frame_view view{};
    khaoz_render_quality_settings quality{};
    khaoz_render_temporal_settings settings{};
    khaoz_render_temporal_diagnostics diagnostics{};
    std::optional<khaoz_render_frame_view> previous;
    bool hdr{};
    bool resolves{};
};

struct temporal_frame {
    temporal_latch primary{};
    bool first{};

    [[nodiscard]] bool active() const noexcept { return primary.diagnostics.active != 0; }
    [[nodiscard]] bool resolve() const noexcept { return first && primary.resolves; }
    void latch(const frame_packet& packet, khaoz_render_frame_view& view, const temporal_latch* last) noexcept;
};

struct motion_images {
    std::array<float, 36> frame{};
    std::vector<float> slots;
    std::vector<std::array<float, 16>> transforms;
    [[nodiscard]] uint32_t bytes() const noexcept;
};

class motion_submissions {
  public:
    void prepare(const frame_packet& packet, prepared_frame& frame);

  private:
    struct pose {
        std::array<float, 16> world;
        std::array<int64_t, 3> anchor;
        bool anchored;
    };
    using generation = std::unordered_map<uint64_t, pose>;
    static uint32_t collect(generation& output, std::span<const std::byte> rows);
    std::optional<int64_t> index_;
    generation previous_;
    generation current_;
    generation pending_;
};

} // namespace khaoz::render
