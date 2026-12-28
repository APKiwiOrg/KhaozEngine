#pragma once

#include "space_refusal.hpp"

#include <span>
#include <variant>

namespace khaoz::worlddata::map {

enum class space_link : std::uint8_t { alias, parent };

using space_chain_result = std::variant<std::span<const topology_record* const>, space_refusal>;

/// Walks the anchored chain with the original record first.
[[nodiscard]] space_chain_result space_chain(const map_effective_view& view, const topology_record& start,
                                             space_link link, std::span<const topology_record*> scratch) noexcept;

[[nodiscard]] space_refusal record_refusal(record_ref reference, space_lookup_record found,
                                           std::string_view expected_type) noexcept;

} // namespace khaoz::worlddata::map
