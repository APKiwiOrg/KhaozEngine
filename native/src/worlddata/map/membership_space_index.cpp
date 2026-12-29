#include "membership_space_index.hpp"

#include "map_text.hpp"

#include <algorithm>

namespace khaoz::worlddata::map {
namespace {

inline constexpr auto bad_link = no_space - 1;

enum class walk_state : std::uint8_t { new_record, visiting, complete };

} // namespace

membership_space_index::membership_space_index(const map_effective_view& view,
                                               std::span<const topology_record* const> records) {
    rows_.reserve(static_cast<std::size_t>(std::ranges::count_if(records, [](const topology_record* record) {
        return record != nullptr && std::holds_alternative<space_record>(record->value);
    })));
    for (const auto* record : records)
        if (record != nullptr && std::holds_alternative<space_record>(record->value))
            rows_.push_back({record});
    std::ranges::sort(rows_, [](const membership_space& a, const membership_space& b) {
        return ordinal_less{}(a.record->id, b.record->id);
    });
    const auto resolve = [&](const std::optional<record_ref>& reference) {
        if (!reference)
            return no_space;
        const auto target = anchored(view, *reference);
        return target == no_space ? bad_link : target;
    };
    for (auto& row : rows_) {
        const auto& space = std::get<space_record>(row.record->value);
        row.parent = resolve(space.parent);
        row.alias = resolve(space.alias_of);
    }
    complete_links();
}

std::size_t membership_space_index::find(std::string_view id) const noexcept {
    const auto found = std::ranges::lower_bound(rows_, id, ordinal_less{},
                                                [](const membership_space& space) { return space.record->id; });
    return found == rows_.end() || found->record->id != id ? no_space : static_cast<std::size_t>(found - rows_.begin());
}

std::size_t membership_space_index::anchored(const map_effective_view& view, record_ref reference) const noexcept {
    const auto found = view.record(reference);
    if (found.record == nullptr || !std::holds_alternative<space_record>(found.record->value))
        return no_space;
    const auto index = find(found.record->id);
    return index != no_space && rows_[index].record == found.record ? index : no_space;
}

void membership_space_index::complete_links() {
    std::vector<walk_state> state(rows_.size());
    std::vector<std::size_t> path;
    path.reserve(rows_.size());
    for (const bool alias : {true, false}) {
        std::ranges::fill(state, walk_state::new_record);
        for (std::size_t i = 0; i < rows_.size(); ++i) {
            std::size_t current = i;
            while (current < rows_.size() && state[current] == walk_state::new_record) {
                path.push_back(current);
                state[current] = walk_state::visiting;
                current = alias ? rows_[current].alias : rows_[current].parent;
            }
            auto root = no_space;
            bool valid = current == no_space;
            if (current == no_space && !path.empty())
                root = path.back();
            if (current < rows_.size() && state[current] == walk_state::complete) {
                root = rows_[current].owner;
                valid = rows_[current].parent_valid;
            }
            for (const auto next : path) {
                state[next] = walk_state::complete;
                if (alias)
                    rows_[next].owner = root;
                else
                    rows_[next].parent_valid = valid;
            }
            path.clear();
        }
    }
}

} // namespace khaoz::worlddata::map
