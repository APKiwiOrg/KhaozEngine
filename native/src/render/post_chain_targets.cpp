#include "post_chain_targets.hpp"

namespace khaoz::render {

void display_post_targets::prepare(gfx::device gpu, const temporal_frame& frame) {
    if (!frame.primary.resolves)
        resources_ = {};
    else if (frame.resolve() && resources_.empty())
        resources_ = pass_resources{gpu};
}

} // namespace khaoz::render
