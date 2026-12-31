#include "map_random_edit_digests.hpp"

#include "worlddata/map/folder_digests.hpp"

#include <array>
#include <cstddef>

namespace map_random {
namespace {

using khaoz::worlddata::map::short_digest;
using khaoz::worlddata::map::square_kind_names;

static_assert(square_kind_names == std::array<std::string_view, 9>{"ground", "solid", "water", "rooms", "looks",
                                                                   "plants", "paint", "lights", "game"});

std::optional<digest_square> home_of(const digest_snapshot& state, const std::string& key) {
    const auto found = state.homes.find(key);
    return found == state.homes.end() ? std::nullopt : std::optional(found->second);
}

std::optional<short_digest> digest_of(const digest_snapshot& state, digest_square home, std::size_t kind) {
    const auto found = state.squares.find(home);
    return found == state.squares.end() ? std::nullopt : found->second[kind];
}

struct expected_digests {
    unsigned changed = 0;
    unsigned unchanged = 0;
};

} // namespace

std::string edit_subject_key(std::string_view kind, std::string_view id) {
    return std::string(kind).append(":").append(id);
}

std::optional<digest_failure> check_edit_digests(const map_edit& edit, const digest_snapshot& before,
                                                 const digest_snapshot& after) {
    if (edit.changes_settings && before.settings == after.settings)
        return digest_failure{std::nullopt, "settings digest stayed equal"};

    std::map<digest_square, expected_digests> expected;
    for (const auto& subject : edit.subjects) {
        const auto [changed, unchanged, relocated] = subject.digests;
        if (changed == 0 && unchanged == 0 && relocated == 0)
            continue;
        const auto key = edit_subject_key(subject.kind, subject.id);
        const auto prior = home_of(before, key);
        const auto next = home_of(after, key);
        if (!prior && !next)
            return digest_failure{std::nullopt, "no authored home for " + key};
        if (prior == next) {
            auto& rules = expected[*prior];
            rules.changed |= changed;
            rules.unchanged |= unchanged;
        } else {
            if (prior)
                expected[*prior].changed |= changed | relocated;
            if (next)
                expected[*next].changed |= changed | relocated;
        }
    }
    for (const auto& [home, rules] : expected)
        for (std::size_t kind = 0; kind < square_kind_names.size(); ++kind) {
            const auto bit = 1U << kind;
            const auto changed = (rules.changed & bit) != 0;
            const auto unchanged = (rules.unchanged & bit) != 0;
            if (!changed && !unchanged)
                continue;
            const auto equal = digest_of(before, home, kind) == digest_of(after, home, kind);
            if (changed == equal) {
                std::string detail(square_kind_names[kind]);
                detail.append(equal ? " digest stayed equal in home (" : " digest changed in home (");
                detail.append(std::to_string(home.first)).append(",").append(std::to_string(home.second)).append(")");
                return digest_failure{home, std::move(detail)};
            }
        }
    return std::nullopt;
}

} // namespace map_random
