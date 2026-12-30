#include "world_columns.hpp"

namespace khaoz::worlddata::nav {

bool world_columns::find(block_place place) const noexcept {
    const auto* found = world_->find(place);
    if (!found) {
        if (world_->exists(place))
            miss(place);
        return false;
    }
    block_ = found;
    const auto& body = found->bodies[body_];
    // Heights that no captured surface has only carry the ranks.
    read_ = body.own() == own_columns::stands ? &found->joined->facts->ground() : &body.columns();
    return true;
}

} // namespace khaoz::worlddata::nav
