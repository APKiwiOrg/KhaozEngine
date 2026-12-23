#pragma once

#include "pass_resources.hpp"
#include "temporal_state.hpp"

#include <array>
#include <memory>
#include <optional>

namespace khaoz::render {

struct history_extent {
    uint32_t width;
    uint32_t height;
    uint32_t internal_width;
    uint32_t internal_height;
    gfx::token device;
    bool operator==(const history_extent&) const = default;
};

struct history_slot {
    gfx::owned_handle<gfx::object_kind::texture> color;
    gfx::owned_handle<gfx::object_kind::texture> confidence;
    gfx::owned_handle<gfx::object_kind::texture> depth;
    gfx::owned_handle<gfx::object_kind::texture> visibility;
    gfx::owned_handle<gfx::object_kind::framebuffer> resolve;
    gfx::owned_handle<gfx::object_kind::framebuffer> depth_store;
    void abandon() noexcept;
};

// A recording prepares and writes a copy, so a refused record leaves the pair, certificates and jitter as recorded.
class temporal_history {
  public:
    void prepare(gfx::device gpu, const temporal_frame& frame, khaoz_render_temporal_diagnostics& diagnostics);
    [[nodiscard]] const history_slot& read() const { return targets_->slots[read_]; }
    [[nodiscard]] const history_slot& write() const { return targets_->slots[1 - read_]; }
    [[nodiscard]] const history_slot& slot(uint32_t index) const { return targets_->slots.at(index); }
    [[nodiscard]] uint32_t write_index() const noexcept { return 1 - read_; }
    [[nodiscard]] const history_extent& extent() const { return targets_->extent; }

    // Fixed when the pair flips to an index, so a repeated record reads what the first one did.
    [[nodiscard]] const visibility_read& visibility() const noexcept { return visibility_; }
    // Certifies the slot this record wrote. The next frame reads it only if the record succeeds.
    void store_visibility(bool fully_lit, std::array<float, 2> jitter) noexcept;
    // Stands in for the key shadow visibility of a scene pass without that attachment.
    [[nodiscard]] gfx::texture_handle lit_visibility(gfx::device gpu);

    // The opaque copy, the split images and the resolve sets, released with the targets they name.
    [[nodiscard]] pass_resources& scratch() noexcept { return scratch_; }
    // Everything the Fine grid adds. Empty while the history keeps Display alone.
    [[nodiscard]] pass_resources& detail() noexcept { return detail_; }
    // Drops the sets over scene images a record replaced. The view that did so can leave the resolve unprepared.
    void release_sets_naming(std::span<const uint64_t> images);
    // Keeps the Display images of a frame whose Fine grid the device refused, and resets what they held.
    void drop_detail(khaoz_render_temporal_diagnostics& diagnostics) noexcept;
    void abandon() noexcept;

  private:
    struct targets {
        history_extent extent{};
        std::array<history_slot, 2> slots;
        targets(gfx::device gpu, history_extent size);
    };

    void release() noexcept;

    std::shared_ptr<targets> targets_;
    pass_resources scratch_;
    pass_resources detail_;
    uint32_t grid_{};
    std::array<bool, 2> fully_lit_{};
    std::optional<uint32_t> seeded_;
    std::array<float, 2> stored_jitter_{};
    int64_t index_{-1};
    uint32_t read_{};
    uint32_t generation_{};
    visibility_read visibility_{};
};

} // namespace khaoz::render
