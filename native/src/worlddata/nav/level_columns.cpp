#include "level_columns.hpp"

#include <algorithm>
#include <array>
#include <cmath>

namespace khaoz::worlddata::nav {

body_size level_columns::size_of(const path_world& list, uint32_t body) noexcept {
    constexpr float least = 0.001F;
    const auto& numbers = list.identity().bodies[body].numbers;
    // A capsule is at least as high as it is wide. Floors just that far apart can be rounded to a little less.
    const float room = std::max(static_cast<float>(std::max(numbers.height, 2.0 * numbers.radius)) - least, least);
    const double steepest = numbers.step / list.extent().cell_size;
    const double lift = numbers.radius * (std::sqrt(1.0 + 2.0 * steepest * steepest) - 1.0);
    // Half the room keeps the middle of a column clear for a body that does not quite rest there.
    return {std::max(static_cast<float>(numbers.step), least), room, std::min(static_cast<float>(lift), room * 0.5F)};
}

bool level_columns::beside_closed(direction column) noexcept {
    if (!closes_)
        return false;
    // The columns at the corners lie in all the blocks around.
    constexpr std::array corners{direction{-1, -1}, direction{1, -1}, direction{-1, 1}, direction{1, 1}};
    return std::ranges::any_of(corners, [&](direction to) {
        const auto place = block_of(column.x + to.x, column.z + to.z);
        return !at({column.x + to.x, column.z + to.z}) && world_->exists(place);
    });
}

void level_columns::enter(block_place place) noexcept {
    known_ = true;
    place_ = place;
    found_ = nullptr;
    read_ = nullptr;
    const block* facts = nullptr;
    if (holds_) {
        const auto held = std::ranges::find(held_, place, [](const auto& facts) { return facts->place(); });
        if (held != held_.end())
            facts = held->get();
    } else if (const auto* loaded = world_->find(place)) {
        facts = loaded->facts.get();
    }
    if (facts) {
        found_ = &facts->bodies()[body_];
        read_ = &facts->read_by(*found_);
    }
    missing_ = !found_ && !closes_ && world_->exists(place);
    if (missing_)
        lack(place);
}

} // namespace khaoz::worlddata::nav
