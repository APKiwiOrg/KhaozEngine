#pragma once

#include "arrival_groups.hpp"
#include "space_refusal.hpp"

#include <cstddef>
#include <span>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

enum class space_link : std::uint8_t { alias, parent };

using space_chain_result = std::variant<std::span<const topology_record* const>, space_refusal>;

/// The storage of a walk along links, which the caller keeps.
struct space_walk {
    std::vector<const topology_record*> rows;
    arrival_groups seen;
};

/// Walks the anchored chain with the original record first. The next walk over the same storage overwrites it.
[[nodiscard]] space_chain_result space_chain(const map_effective_view& view, const topology_record& start,
                                             space_link link, std::size_t limit, space_walk& walk);

[[nodiscard]] space_refusal record_refusal(record_ref reference, space_lookup_record found,
                                           std::string_view expected_type) noexcept;

} // namespace khaoz::worlddata::map
