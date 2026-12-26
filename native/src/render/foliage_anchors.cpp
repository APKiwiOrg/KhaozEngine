#include "foliage_anchors.hpp"

#include <span>

namespace khaoz::render {

// A uniform buffer has a segment for each submission in flight, so a later view of a frame cannot rely on the first.
void foliage_anchors::write(pass_context& context, foliage_anchor* anchor) {
    if (anchor == nullptr || anchor->written)
        return;
    written_.push_back(anchor);
    blocks_.push_back(anchor_block(anchor->position, xyz(context.frame.view.render_origin)));
    anchor->written = true;
    context.commands.update_buffer(anchor->block.borrow(), 0, std::as_bytes(std::span{blocks_}.last(1)));
}

void foliage_anchors::keep(pass_context& context) const {
    if (!blocks_.empty())
        context.diagnostics.keep_upload(KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_ANCHORS, std::as_bytes(std::span{blocks_}));
}

void foliage_anchors::finish() noexcept {
    for (auto* const anchor : written_)
        anchor->written = false;
    written_.clear();
    blocks_.clear();
}

} // namespace khaoz::render
