#pragma once

#include "folder_refusal.hpp"
#include "map_folder.hpp"

#include "../json/js_escape.hpp"

#include <algorithm>
#include <cstdint>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

/// Finds a name in its possible buckets and lets each checked page go after taking its answer.
template <typename Read>
[[nodiscard]] folder_answer<std::vector<name_home>> find_folder_name(std::string_view name, std::int32_t buckets,
                                                                     folder_budget& budget, const Read& read) noexcept {
    return folder_guarded({folder_kind::world}, [&]() -> folder_answer<std::vector<name_home>> {
        std::string quoted("\"");
        json::append_escaped(quoted, name);
        quoted.push_back('"');
        std::vector<name_home> homes;
        for (const auto n : id_buckets_of(name, buckets)) {
            const budget_scope charged(budget);
            const auto answer = read(n);
            if (const auto* failure = std::get_if<folder_failure>(&answer))
                return *failure;
            const auto& found = std::get<0>(answer);
            if (!found)
                continue;
            const auto less = [](std::string_view a, std::string_view b) { return canonical_order(a, b) < 0; };
            for (const auto& row : std::ranges::equal_range(found->ids, quoted, less, &id_entry::id))
                homes.push_back({row.square, row.kind, row.kept});
        }
        return homes;
    });
}

} // namespace khaoz::worlddata::map
