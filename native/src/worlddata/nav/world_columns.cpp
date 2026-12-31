#include "world_columns.hpp"

namespace khaoz::worlddata::nav {

bool world_columns::find(block_place place, bool required) const noexcept {
    const auto* found = world_->find(place);
    if (!found)
        return required ? absent(place) : false;
    if (reads_ && !reads_->observe(place, found->facts.get()))
        return false;
    block_ = found;
    const auto& body = found->bodies[body_];
    // Heights that no captured surface has only carry the ranks.
    read_ = body.own() == own_columns::stands ? &found->facts->ground() : &body.columns();
    return true;
}

bool world_columns::absent(block_place place) const noexcept {
    if (world_->exists(place) && (!reads_ || (reads_->observe(place, nullptr) && !reads_->closes_missing())))
        miss(place);
    return false;
}

bool world_columns::row::enter(int x) noexcept {
    const auto [first_x, first_z] = columns_->world_->first_column();
    if (!columns_->enter(block_of(x + first_x, z_ + first_z), false))
        return false;
    read_ = columns_->read_;
    row_ = read_->row_at(in_block_of(z_ + first_z));
    begin_x_ = x - in_block_of(x + first_x);
    begin_z_ = z_ - in_block_of(z_ + first_z);
    return true;
}

void world_columns::row::require(int x) const noexcept {
    const auto [first_x, first_z] = columns_->world_->first_column();
    static_cast<void>(columns_->loaded_at(x + first_x, z_ + first_z));
}

} // namespace khaoz::worlddata::nav
