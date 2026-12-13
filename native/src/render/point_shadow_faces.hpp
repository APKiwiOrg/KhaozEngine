#pragma once

#include "frame_pipelines.hpp"
#include "point_shadow_geometry.hpp"

#include <memory>
#include <span>
#include <vector>

namespace khaoz::render {

struct renderer_state;

class point_shadow_pipelines {
  public:
    void ensure(renderer_state& renderer, frame_pipeline_cache& cache);
    void abandon() noexcept { layout_.abandon(); }

    [[nodiscard]] gfx::layout_handle layout() const noexcept { return layout_.borrow(); }
    [[nodiscard]] gfx::pipeline_handle clear() const noexcept { return clear_->pipeline(); }
    [[nodiscard]] gfx::pipeline_handle caster() const noexcept { return caster_->pipeline(); }

  private:
    gfx::owned_handle<gfx::object_kind::resource_layout> layout_;
    const frame_pipeline* clear_{};
    const frame_pipeline* caster_{};
};

class point_shadow_face_ring {
  public:
    static constexpr uint32_t face_bytes = sizeof(point_face_image);

    point_shadow_face_ring(gfx::device gpu, gfx::layout_handle layout);

    void reserve_transient_rows(uint32_t rows);
    void discard_reserved() noexcept { reserved_.reset(); }
    void ensure(std::size_t rows);
    [[nodiscard]] std::span<point_face_image> prepare();
    [[nodiscard]] std::span<const point_face_image> image() const noexcept { return image_; }
    [[nodiscard]] gfx::buffer_handle buffer() const noexcept { return storage_->buffer.borrow(); }
    [[nodiscard]] gfx::set_handle set() const noexcept { return storage_->set.borrow(); }
    void publish() noexcept { previous_.swap(image_); }
    void abandon() noexcept;

  private:
    struct storage {
        storage(gfx::device gpu, gfx::layout_handle layout, uint32_t faces);

        uint32_t faces;
        gfx::owned_handle<gfx::object_kind::buffer> buffer;
        gfx::owned_handle<gfx::object_kind::resource_set> set;
    };

    [[nodiscard]] uint32_t growth_for(std::size_t rows) const;
    void reserve(std::size_t rows);

    gfx::device gpu_;
    gfx::layout_handle layout_;
    std::unique_ptr<storage> storage_;
    std::unique_ptr<storage> reserved_;
    std::vector<point_face_image> previous_;
    std::vector<point_face_image> image_;
};

} // namespace khaoz::render
