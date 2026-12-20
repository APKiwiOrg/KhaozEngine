#pragma once

#include "frame_packet.hpp"
#include "frame_pipelines.hpp"
#include "frame_targets.hpp"
#include "grade_request.hpp"
#include "recorded_frame_diagnostics.hpp"
#include "recording_slots.hpp"

#include <map>

namespace khaoz::render {

struct renderer_state;
class temporal_history;

struct pass_context {
    renderer_state& renderer;
    const prepared_frame& frame;
    const gfx::recorder& commands;
    gfx::framebuffer_handle host_target;
    const frame_outputs& host_outputs;
    frame_targets& targets;
    frame_pipeline_cache& pipelines;
    recorded_frame_diagnostics& diagnostics;
    khaoz_render_record_results result{};
    grade_request_state grade{};
    bool grade_applied{};
    std::map<uint64_t, gfx::owned_handle<gfx::object_kind::resource_set>> directional_cutouts{};

    const temporal_history* history{};

    [[nodiscard]] const frame_pipeline& pipeline(frame_pipeline_request request, const gfx::pipeline_desc& description,
                                                 gfx::layout_handle set_zero = {}) const;
};

class recording_pass {
  public:
    explicit recording_pass(recording_slot slot) : slot_(slot) {}
    virtual ~recording_pass() = default;

    [[nodiscard]] recording_slot slot() const noexcept { return slot_; }
    [[nodiscard]] virtual pass_access access(const pass_context& context) const = 0;
    virtual void prepare(pass_context& context) = 0;
    virtual void record(pass_context& context) = 0;
    virtual void publish() noexcept {}
    virtual void discard() noexcept {}
    virtual void abandon() noexcept = 0;

  private:
    recording_slot slot_;
};

using pass_list = std::vector<std::unique_ptr<recording_pass>>;

} // namespace khaoz::render
