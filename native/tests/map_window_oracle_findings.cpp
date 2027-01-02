#include "map_window_oracle_findings.hpp"
#include "map_window_oracle_unread_wall.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <ranges>
#include <sstream>
#include <string_view>

namespace map_window_oracle {
namespace {

std::string_view name_of(finding kind) noexcept {
    switch (kind) {
    case finding::long_limit:
        return "limit in a window over 200 m";
    case finding::unread_wall:
        return "wall over no ground";
    case finding::unread_wall_at_other_floor:
        return "wall or stairs of the map at ground of another floor only";
    case finding::unavailable_plants:
        return "plants unavailable in both";
    case finding::ambiguous_plants:
        return "plants ambiguous in both";
    case finding::unprepared_rooms:
        return "rooms that neither side can prepare";
    case finding::refused_scene:
        return "scene refused by both";
    case finding::roof_from_beside:
        return "roof kept visible for somebody in its room beside the window";
    case finding::undrawn_roof_cell:
        return "cell of a linked roof that neither side draws";
    case finding::short_limit:
        return "limit in a window up to 200 m";
    case finding::corrupt_reference:
        return "undeclared reference";
    case finding::building_wall:
        return "wall or stairs of a placed building";
    case finding::roof:
        return "roof";
    case finding::seat:
        return "seat";
    case finding::refused_answer:
        return "another answer refused by both";
    case finding::other:
        return "other difference";
    case finding::count:
        break;
    }
    return {};
}

finding shared_refusal(std::string_view reason) {
    if (reason == "plants Unavailable")
        return finding::unavailable_plants;
    if (reason == "plants Ambiguous")
        return finding::ambiguous_plants;
    if (reason == "rooms NotRepresentable")
        return finding::unprepared_rooms;
    if (reason == "scene NotRepresentable")
        return finding::refused_scene;
    return finding::refused_answer;
}

} // namespace

bool accepted(finding kind) noexcept {
    return kind == finding::long_limit || kind == finding::unread_wall || kind == finding::unavailable_plants ||
           kind == finding::ambiguous_plants || kind == finding::refused_scene || kind == finding::roof_from_beside ||
           kind == finding::undrawn_roof_cell;
}

std::optional<finding> finding_of(const comparison& answer, const scene_scope& scope) {
    if (answer.result == outcome::equal || answer.result == outcome::paint_outside ||
        answer.result == outcome::whole_refusal)
        return std::nullopt;
    if (answer.result == outcome::narrow_limit) {
        const auto& low = scope.surfaces.minimum;
        const auto& high = scope.surfaces.maximum;
        const auto side = std::max(static_cast<double>(high.x) - low.x, static_cast<double>(high.z) - low.z);
        return side > limited_side ? finding::long_limit : finding::short_limit;
    }
    if (answer.narrow_reference_corrupt)
        return finding::corrupt_reference;
    const std::string_view text = answer.description;
    if (text.find(of_a_placed_building) != std::string_view::npos)
        return finding::building_wall;
    if (text.find("authored roof") != std::string_view::npos || text.find("linked roof") != std::string_view::npos)
        return finding::roof;
    if (text.find("authored seat") != std::string_view::npos)
        return finding::seat;
    return finding::other;
}

void finding_groups::add(finding kind, std::uint32_t seed) {
    auto& group = groups_[static_cast<std::size_t>(kind)];
    ++group.windows;
    group.seeds.insert(seed);
}

void finding_groups::observe(std::uint32_t seed, const comparison& answer, const scene_scope& scope) {
    if (const auto kind = finding_of(answer, scope))
        add(*kind, seed);
    if (!answer.unread_wall.empty())
        add(answer.unread_wall_at_other_floor ? finding::unread_wall_at_other_floor : finding::unread_wall, seed);
    if (!answer.visible_roofs.empty())
        add(finding::roof_from_beside, seed);
    if (!answer.undrawn_roof_cells.empty()) {
        if (!groups_[static_cast<std::size_t>(finding::undrawn_roof_cell)].seeds.contains(seed))
            MESSAGE("map " << seed << " roof cells not drawn: " << answer.undrawn_roof_cells);
        add(finding::undrawn_roof_cell, seed);
    }
    if (answer.result == outcome::difference)
        return;
    for (const auto part : std::views::split(std::string_view(answer.whole_problem), '\n')) {
        const std::string_view reason(part.begin(), part.end());
        if (!reason.empty())
            add(shared_refusal(reason), seed);
    }
}

void finding_groups::report() const {
    for (std::size_t i = 0; i < groups_.size(); ++i) {
        const auto& group = groups_[i];
        const auto kind = static_cast<finding>(i);
        std::ostringstream text;
        text << "finding group " << name_of(kind) << " windows=" << group.windows << " seeds=" << group.seeds.size()
             << (accepted(kind) ? " accepted" : " red");
        for (const auto seed : group.seeds)
            text << ' ' << seed;
        MESSAGE(text.str());
    }
}

void finding_groups::require_none(finding kind) const {
    const auto found = groups_[static_cast<std::size_t>(kind)].windows;
    CHECK_MESSAGE(found == 0, name_of(kind) << " in " << found << " windows");
}

void finding_groups::require_only_accepted() const {
    for (std::size_t i = 0; i < groups_.size(); ++i)
        if (const auto kind = static_cast<finding>(i); !accepted(kind))
            require_none(kind);
}

} // namespace map_window_oracle
