#pragma once

#include "khaoz/khaoz_render.h"
#include "motion_poses.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <vector>

namespace khaoz::render {

struct frame_packet;
struct prepared_frame;
class packed_skins;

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
    // The last pose of each kept skin, moved to this render origin. A skin without one keeps this frame's.
    std::vector<std::optional<skin_pose>> skins;
    std::vector<khaoz_render_bone_matrix> bones;

    void clear() noexcept;
    // Makes room for what these draws can read, so that packing it cannot fail.
    void reserve(std::size_t rigid_rows, const packed_skins& kept);
    // Of the block and the rigid rows. The bytes of a skin count with its pose.
    [[nodiscard]] uint32_t bytes() const noexcept;
    [[nodiscard]] bool reads_history() const noexcept { return frame[32] != 0.0F; }
    // Zero motion for every row and skin, as managed uploads when the record found no history to read.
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
    std::optional<int64_t> index_;
    std::optional<int64_t> prepared_index_;
    motion_generations<rigid_poses> rigid_;
    motion_generations<skin_poses> skins_;
};

} // namespace khaoz::render
