#include "world_columns.hpp"

namespace khaoz::worlddata::nav {

bool world_columns::find(block_place place) const noexcept {
    const auto* found = world_->find(place);
    return found ? observe(*found) : absent(place);
}

bool world_columns::observe(const loaded_block& loaded) const noexcept {
    if (block_ == &loaded)
        return true;
    if (reads_ && !reads_->observe(loaded.place, loaded.facts.get())) {
        stopped_ = true;
        return false;
    }
    block_ = &loaded;
    read_ = &surfaces(loaded);
    return true;
}

const surface_columns& world_columns::surfaces(const loaded_block& loaded) const noexcept {
    const auto& selected = loaded.bodies[body_];
    // Heights that no captured surface has only carry the ranks.
    return selected.own() == own_columns::stands ? loaded.facts->ground() : selected.columns();
}

bool world_columns::absent(block_place place) const noexcept {
    if (!world_->exists(place))
        return false;
    if (reads_ && !reads_->observe(place, nullptr))
        stopped_ = true;
    else if (!reads_ || !reads_->closes_missing())
        miss(place);
    return false;
}

void world_columns::row::enter(int x) noexcept {
    const auto [first_x, first_z] = columns_->world_->first_column();
    const auto place = block_of(x + first_x, z_ + first_z);
    const auto* previous = columns_->block_;
    loaded_ = previous && previous->place == place ? previous : columns_->world_->find(place);
    read_ = nullptr;
    observed_ = false;
    if (loaded_) {
        observed_ = loaded_ == previous || (!columns_->reads_ && columns_->observe(*loaded_));
        read_ = observed_ ? columns_->read_ : &columns_->surfaces(*loaded_);
        row_ = read_->row_at(in_block_of(z_ + first_z));
    }
    begin_x_ = x - in_block_of(x + first_x);
    begin_z_ = z_ - in_block_of(z_ + first_z);
}

bool world_columns::row::closed() const noexcept {
    const auto [first_x, first_z] = columns_->world_->first_column();
    return !loaded_ && columns_->world_->exists(block_of(begin_x_ + first_x, begin_z_ + first_z));
}

void world_columns::row::require(int x) noexcept {
    if (!observed_) {
        const auto [first_x, first_z] = columns_->world_->first_column();
        observed_ = columns_->require(loaded_, x + first_x, z_ + first_z);
    }
}

} // namespace khaoz::worlddata::nav
