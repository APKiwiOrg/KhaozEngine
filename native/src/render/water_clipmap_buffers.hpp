#pragma once

#include "p1_recording_passes.hpp"

namespace khaoz::render {

// The clipmap vertex and index buffers and the grid each plane's slice holds, both staged until a record publishes.
class water_clipmap_buffers {
  public:
    void prepare(gfx::device gpu, const water_images& water);
    void record_uploads(pass_context& context);
    void bind(const gfx::recorder& commands) const;
    void draw(const gfx::recorder& commands, uint32_t plane, const water_clipmap_grid& grid) const;
    void publish() noexcept;
    void discard() noexcept;
    void abandon() noexcept;

  private:
    struct storage {
        gfx::owned_handle<gfx::object_kind::buffer> vertices;
        gfx::owned_handle<gfx::object_kind::buffer> indices;
    };

    struct rebuilt_slice {
        uint32_t plane;
        water_clipmap_extent size;
    };

    [[nodiscard]] const storage& drawn() const noexcept { return grows_ ? pending_ : live_; }
    void reset() noexcept;

    storage live_;
    storage pending_;
    water_clipmap_slices slices_;
    water_clipmap_slices staged_;
    std::vector<rebuilt_slice> rebuilt_;
    std::vector<water_clipmap_vertex> vertices_;
    std::vector<uint32_t> indices_;
    bool prepared_{};
    bool grows_{};
    bool uploaded_{};
};

} // namespace khaoz::render
