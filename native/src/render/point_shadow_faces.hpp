#pragma once

#include "frame_pipelines.hpp"
#include "point_shadow_geometry.hpp"
#include "shadow_cast_kind.hpp"

#include <array>
#include <memory>
#include <span>
#include <vector>

namespace khaoz::render {

struct pass_context;
struct renderer_state;

// A pipeline over the point atlases, whose spans the caller keeps alive.
[[nodiscard]] gfx::pipeline_desc point_caster_pipeline(std::span<const gfx::vertex_stream> streams,
                                                       std::span<const gfx::vertex_attribute> attributes) noexcept;

class point_shadow_pipelines {
  public:
    void ensure(renderer_state& renderer, frame_pipeline_cache& cache);
    // Builds the set the casters that discard texels read the interior cut from.
    void bind_interior(pass_context& context);
    void bind_caster(const gfx::recorder& commands, shadow_cast_kind kind, gfx::graphics_set_binding face) const;
    void abandon() noexcept;

    [[nodiscard]] gfx::layout_handle layout() const noexcept { return layout_.borrow(); }
    [[nodiscard]] gfx::pipeline_handle clear() const noexcept { return clear_->pipeline(); }

  private:
    gfx::owned_handle<gfx::object_kind::resource_layout> layout_;
    const frame_pipeline* clear_{};
    std::array<const frame_pipeline*, caster_kinds> casters_{};
    gfx::set_handle interior_set_;
    bool ready_{};
};

class point_shadow_face_ring {
  public:
    static constexpr uint32_t face_bytes = sizeof(point_face_image);

    point_shadow_face_ring(gfx::device gpu, gfx::layout_handle layout, uint32_t base_rows);

    void reserve_transient_rows(uint32_t rows);
    void commit_layout() noexcept;
    void discard_pending() noexcept { pending_.reset(); }
    void ensure(std::size_t rows);
    bool use_layout_capacity(uint32_t rows) noexcept;
    [[nodiscard]] std::span<point_face_image> prepare();
    [[nodiscard]] std::span<const point_face_image> image() const noexcept { return image_; }
    [[nodiscard]] gfx::buffer_handle buffer() const noexcept { return storage_->buffer.borrow(); }
    [[nodiscard]] gfx::set_handle set() const noexcept { return storage_->set.borrow(); }
    void publish() noexcept {
        previous_.swap(image_);
        first_write_ = false;
    }
    void abandon() noexcept;

  private:
    struct storage {
        storage(gfx::device gpu, gfx::layout_handle layout, uint32_t faces);

        uint32_t faces;
        gfx::owned_handle<gfx::object_kind::buffer> buffer;
        gfx::owned_handle<gfx::object_kind::resource_set> set;
    };

    [[nodiscard]] uint32_t growth_for(std::size_t rows) const;
    [[nodiscard]] std::unique_ptr<storage> allocate(uint32_t faces);

    gfx::device gpu_;
    gfx::layout_handle layout_;
    std::unique_ptr<storage> storage_;
    std::unique_ptr<storage> layout_capacity_;
    std::unique_ptr<storage> reserved_;
    std::unique_ptr<storage> pending_;
    bool first_write_{};
    std::vector<point_face_image> previous_;
    std::vector<point_face_image> image_;
};

} // namespace khaoz::render
