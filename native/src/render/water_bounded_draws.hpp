#pragma once

#include "staged_buffer.hpp"
#include "water_bounded_images.hpp"

namespace khaoz::render {

// Draws the bounded surfaces of a view, each from the vertices of its mesh and inside the domain that mesh holds.
class bounded_water_draws {
  public:
    void reserve(pass_context& context) { transforms_.reserve(context, queued(context).meshes.size()); }
    void bind(pass_context& context, gfx::layout_handle layout);
    void upload_transforms(const pass_context& context) const;
    // Their water slots follow the ones of the planes.
    void draw(pass_context& context, const frame_pipeline& pipeline, gfx::set_handle water, uint32_t first_slot) const;
    void publish() noexcept { transforms_.publish(); }
    void discard() noexcept { transforms_.discard(); }
    void abandon() noexcept { transforms_.abandon(); }

  private:
    struct surface {
        uint32_t slot{};
        gfx::set_handle domain; // Empty for a mesh that holds none or is gone.
        gfx::buffer_handle vertices;
        gfx::buffer_handle indices;
        uint32_t index_count{};
        gfx::index_format index_format{};
    };

    [[nodiscard]] surface find(pass_context& context, gfx::layout_handle layout, uint64_t key) const;

    [[nodiscard]] static const bounded_water_images& queued(const pass_context& context) noexcept {
        return context.frame.images.water.bounded;
    }

    staged_buffer transforms_{{sizeof(bounded_water_slot), 4, gfx::buffer_usage::uniform}};
    std::vector<uint32_t> by_mesh_; // The queued surfaces, those of one mesh together.
    std::vector<surface> surfaces_;
};

} // namespace khaoz::render
