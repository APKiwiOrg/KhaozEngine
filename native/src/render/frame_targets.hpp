#pragma once

#include "frame_output_signature.hpp"
#include "gfx/device.hpp"

#include <memory>
#include <optional>
#include <string>
#include <vector>

namespace khaoz::render {

// A copy shares every image, framebuffer and set, so a recording edits a copy and the original stays as recorded.
class frame_targets {
  public:
    frame_targets(gfx::device gpu, frame_target_key key, uint64_t generation);
    void abandon() noexcept;

    [[nodiscard]] const frame_target_layout& layout() const noexcept { return layout_; }
    [[nodiscard]] uint64_t generation() const noexcept { return generation_; }
    [[nodiscard]] uint32_t raster_sample_count() const noexcept { return raster_sample_count_; }
    [[nodiscard]] gfx::texture_handle attachment(frame_target kind) const {
        return images_->attachments.at(index(kind)).borrow();
    }
    [[nodiscard]] gfx::texture_handle texture(frame_target kind) const;
    [[nodiscard]] gfx::texture_handle texture(std::string_view name) const;
    [[nodiscard]] gfx::texture_handle pass_texture(std::string_view name, const gfx::texture_desc& description);
    void release_pass_texture(std::string_view name);
    void release_resource_sets(std::string_view name);
    [[nodiscard]] gfx::framebuffer_handle framebuffer(std::span<const gfx::texture_handle> colors,
                                                      gfx::texture_handle depth = {});
    [[nodiscard]] gfx::set_handle resource_set(std::string_view name, gfx::layout_handle layout,
                                               std::span<const gfx::resource_binding> bindings);

  private:
    using image = gfx::owned_handle<gfx::object_kind::texture>;
    using target = gfx::owned_handle<gfx::object_kind::framebuffer>;
    using set = gfx::owned_handle<gfx::object_kind::resource_set>;

    struct viewport_images {
        std::array<image, frame_target_count> attachments;
        std::array<image, frame_target_count> resolved;
    };

    struct named_image {
        std::string name;
        gfx::texture_desc description;
        image texture;
    };

    struct framebuffer_entry {
        std::vector<gfx::texture_handle> colors;
        gfx::texture_handle depth;
        target framebuffer;
    };

    struct set_entry {
        std::string name;
        gfx::layout_handle layout;
        std::vector<gfx::resource_binding> bindings;
        set resource;
    };

    static constexpr size_t index(frame_target kind) noexcept { return static_cast<size_t>(kind); }

    gfx::device gpu_;
    frame_target_layout layout_;
    uint64_t generation_;
    uint32_t raster_sample_count_{};
    std::shared_ptr<viewport_images> images_;
    std::vector<std::shared_ptr<named_image>> pass_images_;
    std::vector<std::shared_ptr<framebuffer_entry>> framebuffers_;
    std::vector<std::shared_ptr<set_entry>> sets_;
};

class frame_target_cache {
  public:
    [[nodiscard]] frame_targets& ensure(gfx::device gpu, frame_target_key key);
    void abandon() noexcept;

  private:
    std::optional<frame_targets> active_;
};

} // namespace khaoz::render
