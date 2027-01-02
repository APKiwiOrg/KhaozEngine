#include "map_window_oracle_findings.hpp"
#include "map_window_oracle_unread_wall.hpp"

#include <doctest/doctest.h>

#include <algorithm>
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
    case finding::other:
        return "other difference";
    case finding::count:
        break;
    }
    return {};
}

} // namespace

bool accepted(finding kind) noexcept {
    return kind == finding::long_limit || kind == finding::unread_wall || kind == finding::unread_wall_at_other_floor ||
           kind == finding::unavailable_plants;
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
    if (text.find("authored roof") != std::string_view::npos)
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
    if (answer.whole_problem.find("plants Unavailable") != std::string::npos && answer.result != outcome::difference)
        add(finding::unavailable_plants, seed);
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

} // namespace map_window_oracle
