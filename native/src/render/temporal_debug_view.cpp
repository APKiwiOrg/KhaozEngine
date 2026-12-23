#include "temporal_debug_view.hpp"

#include "temporal_history.hpp"

namespace khaoz::render {

pass_access temporal_debug_view::access(const pass_context& context) const {
    static constexpr std::array reads{resolved_history};
    static constexpr std::array writes{recording_target{frame_target::host}};
    return {reads, writes, shows_resolve(context.frame)};
}

void temporal_debug_view::prepare(pass_context& context) {
    draw_ = resolve_.replay(context, debug_programs, post_pipeline(context.host_outputs), 2);
    // Held with the scene targets, because the history drops every set that does not name the scene depth.
    draw_.sets[1] = context.targets.resource_set("temporal.debug.mode", draw_.pipeline->layout(1),
                                                 std::array{uniforms_.debug_mode.binding()});
    draw_.target = context.host_target;
}

void temporal_debug_view::record(pass_context& context) { draw_.record(context); }

} // namespace khaoz::render
