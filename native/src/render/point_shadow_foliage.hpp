#pragma once

#include "casting_patch.hpp"
#include "point_caster_index.hpp"
#include "point_shadow_faces.hpp"
#include "rigid_image.hpp"
#include "staged_buffer.hpp"

#include <map>
#include <optional>
#include <span>
#include <vector>

namespace khaoz::render {

// The casting plants of a frame as rigid casters in their rest pose. Each batch in the world keeps one buffer of them
// for its life. Anchored plants are drawn from the instances of their batch, whose slots are the plants themselves.
class point_shadow_foliage {
  public:
    struct row {
        std::size_t first{};
        std::size_t count{};
    };

    // All that the map of a light knows of a plant.
    struct caster {
        resource_token mesh;              // Not its key, which can move to another mesh between two records.
        const plant_transform& transform; // From the anchor, if there is one.
        const anchor_position* anchor{};
    };

    void forget_released(const foliage_batch_store& batches);
    // Adds the submitted plants to the index, batch after batch, and a patch that came twice once. The patches have to
    // live until the record ends.
    void collect(std::span<const casting_patch> patches, const asset_store& assets, bool fused,
                 point_caster_index& index);
    // The number of a plant in the index.
    [[nodiscard]] caster at(uint32_t number) const noexcept;

    void begin_rows() noexcept { runs_.clear(); }
    // Joins the plants a light sees to runs of neighbours with one mesh. The light is its row of the packet.
    [[nodiscard]] row add_row(std::span<const uint32_t> numbers, uint32_t light);
    [[nodiscard]] const khaoz_render_foliage_point_run& call(std::size_t run) const noexcept { return runs_[run].call; }
    void prepare(pass_context& context, const point_shadow_pipelines& pipelines);
    // Writes the batches that are not on the device yet, or stand there relative to another origin.
    void upload_plants(pass_context& context);
    [[nodiscard]] uint32_t draw(const pass_context& context, row runs, const point_shadow_pipelines& pipelines,
                                gfx::graphics_set_binding face) const;
    void keep_runs(pass_context& context);
    void publish() noexcept { finish(true); }
    void discard() noexcept { finish(false); }
    void abandon() noexcept;

  private:
    // A caller can create the mesh of a patch after the batch, so what depends on it waits for the first use.
    struct patch_state {
        bool placed{};
        uint32_t slot{};                          // Of its first plant in the buffer, once it is placed.
        std::optional<mesh_shadow_bounds> bounds; // Of the mesh that its spheres were made from.
        bool fused{};
    };

    struct batch_state {
        std::vector<patch_state> patches;
        std::vector<mesh_shadow_bounds> spheres; // Of every casting plant, absolute.
        staged_buffer buffer{{sizeof(rigid_image), 1, gfx::buffer_usage::vertex}};
        uint32_t placed{};                 // Plants with a slot in the buffer.
        std::optional<frame_vec3> origin;  // That the recorded buffer is relative to.
        std::optional<frame_vec3> written; // The same of this record.
        std::optional<uint32_t> source;    // Its place among the batches of this frame.
    };

    struct source {
        batch_state* state;
        uint32_t patch; // One of the patches that name the batch.
    };

    struct prefix {
        uint32_t source;
        uint32_t patch;
        uint32_t count;
    };

    struct plant {
        uint32_t source;
        uint32_t patch;
        uint32_t index; // In the rest pose of the batch.
        uint32_t slot;
    };

    struct run {
        uint32_t source;
        uint32_t patch;
        khaoz_render_foliage_point_run call;
    };

    static void place(batch_state& state, const foliage_batch_view& batch, const asset_store& assets);
    static void measure(batch_state& state, const casting_patch& patch, bool fused);
    void add_plants(point_caster_index& index);
    void finish(bool recorded) noexcept;

    std::map<resource_token, batch_state> batches_;
    std::span<const casting_patch> patches_;
    std::vector<source> sources_;
    std::vector<prefix> prefixes_;
    std::vector<plant> plants_;
    uint32_t first_number_{};
    const frame_pipeline* anchored_{}; // Only while an anchored batch casts.
    std::vector<run> runs_;
    std::vector<rigid_image> images_;
    std::vector<khaoz_render_foliage_point_run> calls_;
};

} // namespace khaoz::render
