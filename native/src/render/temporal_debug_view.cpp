#include "temporal_debug_view.hpp"

#include "temporal_history.hpp"

namespace khaoz::render {

pass_access temporal_debug_view::access(const pass_context& context) const {
    static constexpr std::array reads{resolved_history};
    static constexpr std::array writes{recording_target{frame_target::host}};
    return {reads, writes, shows_resolve(context.frame)};
}

void temporal_debug_view::prepare(pass_context& context) {
    draw_ = resolve_.replay(context, debug_replay);
    draw_.target = context.host_target;
}

void temporal_debug_view::record(record_context& context) { draw_.record(context); }

} // namespace khaoz::render
