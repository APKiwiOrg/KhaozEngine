#pragma once

#include "gfx/device.hpp"

#include <memory>
#include <string>
#include <vector>

namespace khaoz::render {

// A copy shares every image, framebuffer and set, so a recording edits a copy and the original stays as recorded.
class pass_resources {
  public:
    pass_resources() = default;
    explicit pass_resources(gfx::device gpu) : gpu_(gpu) {}
    void abandon() noexcept;

    [[nodiscard]] bool holds(std::string_view name) const noexcept;
    void append_images(std::vector<uint64_t>& ids) const;
    [[nodiscard]] gfx::texture_handle image(std::string_view name) const;
    [[nodiscard]] gfx::texture_handle ensure_image(std::string_view name, const gfx::texture_desc& description);
    void release_image(std::string_view name);
    void release_sets(std::string_view name);
    void release_sets() noexcept { sets_.clear(); }
    void release_sets_without(std::string_view name, uint64_t resource);
    void release_sets_except(std::string_view name, std::span<const gfx::resource_binding> bindings);
    void release_sets_naming(std::span<const uint64_t> resources);
    [[nodiscard]] gfx::framebuffer_handle framebuffer(std::span<const gfx::texture_handle> colors,
                                                      gfx::texture_handle depth = {});
    // A set whose bindings alternate between frames takes one slot per alternative.
    [[nodiscard]] gfx::set_handle resource_set(std::string_view name, gfx::layout_handle layout,
                                               std::span<const gfx::resource_binding> bindings, uint32_t slot = 0);

  private:
    struct named_image {
        std::string name;
        gfx::texture_desc description;
        gfx::owned_handle<gfx::object_kind::texture> texture;
    };

    struct framebuffer_entry {
        std::vector<gfx::texture_handle> colors;
        gfx::texture_handle depth;
        gfx::owned_handle<gfx::object_kind::framebuffer> framebuffer;
    };

    struct set_entry {
        std::string name;
        uint32_t slot;
        gfx::layout_handle layout;
        std::vector<gfx::resource_binding> bindings;
        gfx::owned_handle<gfx::object_kind::resource_set> resource;
    };

    gfx::device gpu_{gfx::device_handle{}};
    std::vector<std::shared_ptr<named_image>> images_;
    std::vector<std::shared_ptr<framebuffer_entry>> framebuffers_;
    std::vector<std::shared_ptr<set_entry>> sets_;
};

} // namespace khaoz::render
