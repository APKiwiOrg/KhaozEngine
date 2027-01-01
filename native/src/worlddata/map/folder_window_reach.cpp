#include "folder_squares.hpp"

#include "folder_refusal.hpp"

#include <algorithm>
#include <optional>
#include <span>
#include <utility>
#include <variant>

namespace khaoz::worlddata::map {

void folder_squares::keep_reach(std::span<const square_place> selected) {
    if (store_ == nullptr)
        return;
    const auto before = [](square_place a, square_place b) { return place_order(a, b) < 0; };
    for (auto& region : regions_) {
        if (!region->reach_read || region->reach_compacted)
            continue;
        const auto matches = std::ranges::equal_range(selected, region->place, before, region_of);
        const folder_file name{folder_kind::reach, region->place};
        auto answer = folder_guarded(name, [&]() -> folder_answer<held_piece<retained_reach_rows>> {
            return retained_reach_rows::keep(region->reach.shared(), {matches.begin(), matches.end()}, budget_);
        });
        if (const auto* failure = std::get_if<folder_failure>(&answer))
            throw folder_refused(*failure);
        region->kept_reach = std::get<held_piece<retained_reach_rows>>(std::move(answer));
        region->reach_compacted = true;
    }
}

std::optional<reached_square_rows> folder_squares::reached(square_place square) const noexcept {
    const auto* found = region(region_of(square));
    if (found == nullptr)
        return state(square) == square_state::not_loaded ? std::nullopt : std::optional(reached_square_rows{});
    if (found->reach_compacted)
        return found->kept_reach ? found->kept_reach->at(square) : std::nullopt;
    if (!found->reach_read)
        return std::nullopt;
    if (const auto* whole = found->reach.get())
        return reached_square_rows{whole->things_of(square), whole->names_of(square), whole->plants_of(square),
                                   whole->backs_of(square)};
    return reached_square_rows{};
}

} // namespace khaoz::worlddata::map
