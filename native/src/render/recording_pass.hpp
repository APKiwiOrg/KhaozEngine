#pragma once

#include "frame_packet.hpp"
#include "frame_pipelines.hpp"
#include "frame_targets.hpp"
#include "grade_request.hpp"
#include "post_chain_targets.hpp"
#include "recorded_frame_diagnostics.hpp"
#include "recording_slots.hpp"
#include "recording_timing.hpp"

namespace khaoz::render {

struct renderer_state;
class temporal_history;
class recording_meshes;
class recording_mesh_bindings;

struct pass_context {
    renderer_state& renderer;
    const prepared_frame& frame;
    const gfx::recorder& commands;
    gfx::framebuffer_handle host_target;
    const frame_outputs& host_outputs;
    frame_targets& targets;
    frame_pipeline_cache& pipelines;
    recorded_frame_diagnostics& diagnostics;
    const recording_meshes& meshes;
    khaoz_render_record_results result{};
    grade_request_state grade{};
    bool grade_applied{};

    temporal_history* history{};
    display_post_targets* display{};
    // The state this record uses and publishes. Its validity can be lower than the packet proposed.
    const khaoz_render_temporal_diagnostics* temporal{};
    const motion_images* motion{};

    [[nodiscard]] const frame_pipeline& pipeline(frame_pipeline_request request, const gfx::pipeline_desc& description,
                                                 gfx::layout_handle set_zero = {}) const;
};

struct record_context : pass_context {
    const recording_mesh_bindings& mesh_sets;
};

class recording_pass {
  public:
    explicit recording_pass(recording_slot slot, timing_group timing = timing_group::none)
        : slot_(slot), timing_(timing) {}
    virtual ~recording_pass() = default;

    [[nodiscard]] recording_slot slot() const noexcept { return slot_; }
    [[nodiscard]] timing_group timing() const noexcept { return timing_; }
    [[nodiscard]] virtual pass_access access(const pass_context& context) const = 0;
    virtual void prepare(pass_context& context) = 0;
    // Builds the sets that hold shared set 0 rows in another order, after every active pass has published its rows.
    virtual void bind_shared_rows(pass_context&) {}
    virtual void record(record_context& context) = 0;
    virtual void publish() noexcept {}
    virtual void discard() noexcept {}
    virtual void abandon() noexcept = 0;

  private:
    recording_slot slot_;
    timing_group timing_;
};

using pass_list = std::vector<std::unique_ptr<recording_pass>>;

} // namespace khaoz::render
