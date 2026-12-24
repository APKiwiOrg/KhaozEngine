#pragma once

#include "frame_pipelines.hpp"
#include "point_shadow_faces.hpp"
#include "skin_uploads.hpp"

#include <memory>

namespace khaoz::render {

struct renderer_state;

// The constants of one caster. Only a dissolving program reads the pair after the matrix.
struct point_skin_slot {
    std::array<float, 16> model{};
    float dissolve{};
    float dissolve_complement{};
    std::array<float, 46> tail{};
};

static_assert(sizeof(point_skin_slot) == 256);

// The skins of the point shadow rows, drawn after the rigid casters of each face.
class point_shadow_skins {
  public:
    struct row {
        std::size_t first{};
        std::size_t count{};
    };

    explicit point_shadow_skins(const skin_uploads& uploads) : uploads_(uploads) {}

    // Creates the pipelines and the first slot, which managed creates together with the atlas.
    void ensure(renderer_state& renderer, frame_pipeline_cache& cache, gfx::layout_handle face_layout);
    void begin_rows() noexcept { casters_.clear(); }
    // Adds a row with the casters the light of this packet index sees.
    [[nodiscard]] row add_row(const pass_context& context, uint32_t light);
    // Reserves the slots of the added rows.
    void prepare(pass_context& context);
    void upload_slots(pass_context& context) const;
    [[nodiscard]] uint32_t draw(const pass_context& context, row casters, const point_shadow_pipelines& rigid,
                                gfx::graphics_set_binding face) const;
    void publish() noexcept;
    void discard() noexcept { pending_.reset(); }
    void abandon() noexcept;

  private:
    struct storage {
        storage(gfx::device gpu, gfx::layout_handle layout, uint32_t count);

        uint32_t slots;
        gfx::owned_handle<gfx::object_kind::buffer> buffer;
        gfx::owned_handle<gfx::object_kind::resource_set> set;
    };

    [[nodiscard]] const storage& active() const noexcept { return *(pending_ ? pending_ : live_); }

    skin_uploads uploads_;
    std::array<const frame_pipeline*, caster_kinds> pipelines_{};
    std::unique_ptr<storage> live_;
    std::unique_ptr<storage> pending_;
    std::vector<uint32_t> casters_; // Indices of kept skins, row by row.
    std::vector<point_skin_slot> slots_;
    gfx::set_handle palette_set_;
};

} // namespace khaoz::render
