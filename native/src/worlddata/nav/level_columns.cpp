#include "level_columns.hpp"

#include <algorithm>

namespace khaoz::worlddata::nav {

body_size level_columns::size_of(const path_world& list, uint32_t body) noexcept {
    constexpr float least = 0.001F;
    const auto& numbers = list.identity().bodies[body].numbers;
    // A capsule is at least as high as it is wide. Floors just that far apart can be rounded to a little less.
    return {std::max(static_cast<float>(numbers.step), least),
            std::max(static_cast<float>(std::max(numbers.height, 2.0 * numbers.radius)) - least, least)};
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
