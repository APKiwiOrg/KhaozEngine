#pragma once

#include "casting_patch.hpp"
#include "foliage_anchors.hpp"
#include "p1_recording_passes.hpp"
#include "staged_buffer.hpp"

#include <array>
#include <vector>

namespace khaoz::render {

class foliage_batch_store;

// Uploads the uniform slots and the anchors before any pass that draws foliage or its shadows.
class foliage_upload final : public recording_pass {
  public:
    foliage_upload() : recording_pass(recording_slot::frame_begin, timing_group::model) {}

    [[nodiscard]] pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(record_context& context) override;
    void publish() noexcept override;
    void discard() noexcept override;
    void abandon() noexcept override { slots_.abandon(); }

    // The live casting patches in submission order, seen by the camera or not. A frame without one has none.
    [[nodiscard]] std::span<const casting_patch> casting() const noexcept { return casting_; }
    // The slot a dynamic offset selects.
    [[nodiscard]] gfx::resource_binding slot_binding() const noexcept;

  private:
    // Writes the anchors of the batches and returns the instance bytes that nobody counted yet.
    [[nodiscard]] uint64_t take_batches(pass_context& context);

    staged_buffer slots_{{sizeof(foliage_slot), 4, gfx::buffer_usage::uniform}};
    std::vector<foliage_slot> image_;
    std::vector<casting_patch> casting_;
    foliage_anchors anchors_;
    // The batches whose instances this record is the first to count, given back when it is refused.
    foliage_batch_store* batches_{};
    std::vector<resource_token> claims_;
};

// Creates the pipelines that the foliage of this frame draws with.
void reserve_foliage_pipelines(pass_context& context);

// Draws the visible patches over the targets of the opaque pass, one draw each in submission order.
class foliage_pass final : public recording_pass {
  public:
    foliage_pass(const p1_frame_upload& buffers, const foliage_upload& uploads)
        : recording_pass(recording_slot::opaque, timing_group::model), buffers_(buffers), uploads_(uploads) {}

    [[nodiscard]] pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void bind_shared_rows(pass_context& context) override;
    void record(record_context& context) override;
    void abandon() noexcept override {}

  private:
    struct program {
        const frame_pipeline* pipeline{};
        gfx::set_handle frame; // Of an opaque program. A textured one binds the set of each mesh.
        gfx::set_handle slots;
        gfx::set_handle motion; // Empty in a frame that writes no motion.
    };

    const p1_frame_upload& buffers_;
    const foliage_upload& uploads_;
    // The textured program and the opaque one, then both for anchored plants. One that nothing draws has no pipeline.
    std::array<program, 4> programs_{};
    gfx::framebuffer_handle framebuffer_;
    std::vector<khaoz_render_foliage_call> calls_;
};

} // namespace khaoz::render
