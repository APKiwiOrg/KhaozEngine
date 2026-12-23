#pragma once

#include "khaoz/khaoz_render.h"

#include <array>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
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
    [[nodiscard]] bool reads_history() const noexcept { return frame[32] != 0.0F; }
    // Zero motion for every row, as managed uploads when the record found no history to read.
    [[nodiscard]] motion_images without_history() const;
};

// What the last recorded visibility store left for the slot this frame reads.
struct visibility_read {
    std::array<float, 2> jitter{};
    bool ready{};
    bool fully_lit{};
};

class motion_submissions {
  public:
    void prepare(const frame_packet& packet, prepared_frame& frame);
    void note_recorded() noexcept;

  private:
    struct pose {
        uint64_t key;
        std::array<float, 16> world;
        std::array<int64_t, 3> anchor;
        bool anchored;
    };
    class generation {
      public:
        uint32_t reserve(std::span<const std::byte> rows);
        void collect(std::span<const std::byte> rows, uint32_t count) noexcept;
        [[nodiscard]] const pose* find(uint64_t key) const noexcept;
        [[nodiscard]] uint32_t size() const noexcept { return used_; }

      private:
        [[nodiscard]] std::size_t bucket(uint64_t key) const noexcept;
        std::vector<uint32_t> buckets_;
        std::vector<pose> entries_;
        std::size_t mask_{};
        uint32_t used_{};
    };

    std::optional<int64_t> index_;
    std::optional<int64_t> prepared_index_;
    bool carry_{};
    generation previous_;
    generation current_;
    generation pending_;
    generation replay_;
};

} // namespace khaoz::render
