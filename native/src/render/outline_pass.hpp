#pragma once

#include "outline_images.hpp"
#include "outline_masks.hpp"
#include "outline_pose_buffers.hpp"

#include <map>

namespace khaoz::render {

// The programs that draw one mask. The posed one deforms rest vertices, and only a frame with such a part has it.
struct outline_mask_programs {
    const frame_pipeline* rigid{};
    const frame_pipeline* posed{};
};

// Draws each group of outlined parts into the masks and its border over the displayed image, group after group.
class outline_pass final : public recording_pass {
  public:
    outline_pass() : recording_pass(recording_slot::after_blit, timing_group::post) {}

    [[nodiscard]] pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void bind_shared_rows(pass_context& context) override;
    void record(record_context& context) override;
    void publish() noexcept override;
    void discard() noexcept override;
    void abandon() noexcept override;

  private:
    using set_owner = gfx::owned_handle<gfx::object_kind::resource_set>;

    void prepare_parts(pass_context& context);
    void prepare_composites(pass_context& context);
    [[nodiscard]] uint32_t draw_parts(pass_context& context, const outline_run& group,
                                      const outline_mask_programs& programs) const;

    staged_buffer slots_{{sizeof(outline_slot), 4, gfx::buffer_usage::uniform}};
    std::vector<pass_uniform<sizeof(outline_composite)>> composites_;
    std::size_t published_composites_{};
    std::vector<gfx::set_handle> composite_sets_;
    // The sets of cut out parts, by the albedo they sample. The list that draws them keeps them.
    std::map<gfx::token, set_owner> cutouts_;
    outline_masks masks_;
    outline_pose_buffers poses_;
    outline_mask_programs full_;
    outline_mask_programs visible_;
    const frame_pipeline* composite_{};
    gfx::set_handle draw_set_;
    gfx::set_handle opaque_set_;
    gfx::set_handle interior_set_;
};

} // namespace khaoz::render
