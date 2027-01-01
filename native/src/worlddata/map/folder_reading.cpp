#include "folder_reading.hpp"

#include "folder_refusal.hpp"

#include "../json/js_escape.hpp"

#include <algorithm>

namespace khaoz::worlddata::map {
namespace {

bool covers(const asked_squares& wide, const asked_squares& narrow) noexcept {
    return (wide.parts | narrow.parts) == wide.parts && wide.window.first.x <= narrow.window.first.x &&
           wide.window.first.z <= narrow.window.first.z && wide.window.last.x >= narrow.window.last.x &&
           wide.window.last.z >= narrow.window.last.z;
}

} // namespace

void folder_reading::charge(std::uint64_t bytes) {
    if (!budget_.charge(bytes))
        throw budget_exceeded{};
    charged_ += bytes;
}

void folder_reading::note(square_place square, square_parts parts) {
    const auto before = [](square_place a, square_place b) { return place_order(a, b) < 0; };
    const auto at = std::ranges::lower_bound(read_, square, before, &square_read::place);
    if (at != read_.end() && at->place == square) {
        at->parts = at->parts | parts;
        return;
    }
    // Room for the row and for the older half of the list while it grows.
    charge(3 * sizeof(square_read));
    read_.insert(at, {square, parts});
}

const loaded_square* folder_reading::take(square_place square, square_parts parts) {
    if (squares_.state(square) == square_state::not_loaded)
        return nullptr;
    note(square, parts);
    const auto* found = squares_.find(square);
    if (found != nullptr && found->damage)
        throw folder_refused(*found->damage);
    if (found == nullptr)
        if (const auto* region = squares_.region(region_of(square)); region != nullptr && region->damage)
            throw folder_refused(*region->damage);
    return found;
}

void folder_reading::look(const square_window& window, square_parts parts) {
    const asked_squares row{window, parts};
    if (std::ranges::any_of(asked_, [&](const asked_squares& other) { return covers(other, row); }))
        return;
    std::erase_if(asked_, [&](const asked_squares& other) { return covers(row, other); });
    charge(3 * sizeof(asked_squares));
    asked_.push_back(row);
}

bool folder_reading::reach_read(square_place square) const noexcept { return squares_.reached(square).has_value(); }

void folder_reading::keep_reach() {
    const budget_room room(budget_, sizeof(square_place) * read_.size());
    std::vector<square_place> selected;
    selected.reserve(read_.size());
    for (const auto& row : read_)
        if (row.parts.has(square_part::reach))
            selected.push_back(row.place);
    const auto before = [](square_place a, square_place b) { return place_order(a, b) < 0; };
    std::ranges::sort(selected, before, region_of);
    squares_.keep_reach(selected);
    if (squares_.store() != nullptr)
        for (const auto& square : squares_.all())
            square->release_ground_source();
    finished_ = true;
}

std::string page_text(std::string_view name) {
    std::string text("\"");
    json::append_escaped(text, name);
    return text.append("\"");
}

std::optional<square_place> folder_reading::led_to(thing_kind kind, std::string_view id) const noexcept {
    for (const auto& row : read_) {
        const auto reached = row.parts.has(square_part::reach) ? squares_.reached(row.place) : std::nullopt;
        if (!reached)
            continue;
        const auto names = reached->names;
        const auto before = [](const name_entry& a, const name_entry& b) { return page_before(a, b); };
        const auto at = std::ranges::lower_bound(names, name_entry{row.place, {}, id, kind}, before);
        if (at != names.end() && at->kind == kind && at->id == id)
            return at->owner;
    }
    return std::nullopt;
}

const reach_entry* folder_reading::reaching_from(square_place owner, thing_kind kind,
                                                 std::string_view id) const noexcept {
    for (const auto& row : read_) {
        const auto reached = row.parts.has(square_part::reach) ? squares_.reached(row.place) : std::nullopt;
        if (!reached)
            continue;
        for (const auto& thing : reached->things)
            if (thing.kind == kind && !thing.patch && thing.owner == owner && thing.id == id)
                return &thing;
    }
    return nullptr;
}

std::span<const back_entry> folder_reading::backs_of(square_place square) {
    note(square, square_part::reach);
    return squares_.reached(square).value_or(reached_square_rows{}).backs;
}

std::span<const plant_entry> folder_reading::plants_of(square_place square) {
    note(square, square_part::reach);
    const auto* region = squares_.region(region_of(square));
    return region != nullptr && region->reach ? region->reach->plants_of(square) : std::span<const plant_entry>();
}

std::span<const reach_entry> folder_reading::reaching(square_place square) {
    note(square, square_part::reach);
    return squares_.reached(square).value_or(reached_square_rows{}).things;
}

} // namespace khaoz::worlddata::map
