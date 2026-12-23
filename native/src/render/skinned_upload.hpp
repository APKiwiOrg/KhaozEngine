#pragma once

#include "p1_recording_passes.hpp"

#include <memory>
#include <vector>

namespace khaoz::render {

inline constexpr uint32_t skin_palette_bytes = KHAOZ_RENDER_MAX_SKIN_BONES * sizeof(khaoz_render_bone_matrix);

// A uniform buffer with one slot per kept skin. A larger one waits beside the recorded one until the record publishes.
class skin_slot_buffer {
  public:
    explicit skin_slot_buffer(uint32_t slot_bytes) noexcept : slot_bytes_(slot_bytes) {}

    void reserve(gfx::device gpu, std::size_t slots);
    void publish() noexcept;
    void discard() noexcept { pending_.reset(); }
    void abandon() noexcept;

    [[nodiscard]] gfx::buffer_handle buffer() const noexcept { return (pending_ ? pending_ : live_)->buffer.borrow(); }
    // The first slot, which each draw moves with its dynamic offset.
    [[nodiscard]] gfx::resource_binding window() const noexcept { return {buffer().id(), 0, slot_bytes_}; }

  private:
    struct storage {
        gfx::owned_handle<gfx::object_kind::buffer> buffer;
        std::size_t slots;
    };

    uint32_t slot_bytes_;
    std::unique_ptr<storage> live_;
    std::unique_ptr<storage> pending_;
};

class skinned_upload final : public recording_pass {
  public:
    skinned_upload() : recording_pass(recording_slot::frame_begin) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(pass_context& context) override;
    void publish() noexcept override;
    void discard() noexcept override;
    void abandon() noexcept override;

    [[nodiscard]] gfx::resource_binding header() const noexcept { return headers_.window(); }
    [[nodiscard]] gfx::resource_binding palette() const noexcept { return palettes_.window(); }

  private:
    skin_slot_buffer headers_{sizeof(skin_header_slot)};
    skin_slot_buffer palettes_{skin_palette_bytes};
    std::vector<std::byte> palette_image_;
};

} // namespace khaoz::render
