#pragma once

#include "asset_graph.hpp"

#include <cstddef>
#include <map>
#include <span>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

namespace asset_wire {
using asset_edges = std::vector<std::vector<std::string_view>>;
void check_asset_graph(const asset_graph& graph, const asset_edges& edges,
                       std::span<const asset_descriptor* const> authored,
                       const std::map<std::string_view, std::size_t, ordinal_less>& resource_ids);
} // namespace asset_wire

} // namespace khaoz::worlddata::map
