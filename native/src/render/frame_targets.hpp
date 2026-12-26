#pragma once

#include "frame_output_signature.hpp"
#include "pass_resources.hpp"

#include <memory>
#include <optional>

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
    [[nodiscard]] gfx::texture_handle texture(std::string_view name) const { return passes_.image(name); }
    [[nodiscard]] gfx::texture_handle pass_texture(std::string_view name, const gfx::texture_desc& description) {
        return passes_.ensure_image(name, description);
    }
    void release_pass_texture(std::string_view name) { passes_.release_image(name); }
    void release_resource_sets(std::string_view name) { passes_.release_sets(name); }
    [[nodiscard]] gfx::framebuffer_handle framebuffer(std::span<const gfx::texture_handle> colors,
                                                      gfx::texture_handle depth = {}) {
        return passes_.framebuffer(colors, depth);
    }
    [[nodiscard]] gfx::set_handle resource_set(std::string_view name, gfx::layout_handle layout,
                                               std::span<const gfx::resource_binding> bindings) {
        return passes_.resource_set(name, layout, bindings);
    }

    [[nodiscard]] pass_resources& passes() noexcept { return passes_; }
    [[nodiscard]] std::vector<uint64_t> images() const;

  private:
    using image = gfx::owned_handle<gfx::object_kind::texture>;

    struct viewport_images {
        std::array<image, frame_target_count> attachments;
        std::array<image, frame_target_count> resolved;
    };

    static constexpr size_t index(frame_target kind) noexcept { return static_cast<size_t>(kind); }

    frame_target_layout layout_;
    uint64_t generation_;
    uint32_t raster_sample_count_{};
    std::shared_ptr<viewport_images> images_;
    pass_resources passes_;
};

class frame_target_cache {
  public:
    [[nodiscard]] frame_targets& ensure(gfx::device gpu, frame_target_key key);
    [[nodiscard]] const frame_targets* active() const noexcept { return active_ ? &*active_ : nullptr; }
    void release_sets_naming(uint64_t resource);
    // The images held here that a record over these targets leaves behind.
    [[nodiscard]] std::vector<uint64_t> replaced_by(const frame_targets& targets) const;
    void abandon() noexcept;

  private:
    std::optional<frame_targets> active_;
};

} // namespace khaoz::render
