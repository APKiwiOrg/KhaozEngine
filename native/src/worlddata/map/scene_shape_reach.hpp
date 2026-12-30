#pragma once

#include "asset_graph.hpp"
#include "scene_metadata.hpp"

#include <cstddef>
#include <map>
#include <memory>
#include <optional>
#include <span>
#include <string_view>
#include <variant>

namespace khaoz::worlddata::map {

using scene_reach_result = std::variant<double, refusal>;

[[nodiscard]] scene_reach_result read_scene_shape_reach(std::span<const std::byte> payload) noexcept;

/// A capture measures each verified collision or selection resource once.
class scene_shape_reach {
  public:
    explicit scene_shape_reach(std::shared_ptr<const asset_graph> graph) noexcept : graph_(std::move(graph)) {}

    [[nodiscard]] const asset_descriptor* asset(std::string_view id) const noexcept {
        return graph_ ? graph_->find_asset(id) : nullptr;
    }
    [[nodiscard]] scene_reach_result radius(const asset_descriptor& asset, scene_scan& scan) noexcept;

  private:
    double resource(const std::optional<std::string>& id, scene_scan& scan);

    std::shared_ptr<const asset_graph> graph_;
    std::optional<std::map<std::string_view, double, ordinal_less>> radii_;
};

} // namespace khaoz::worlddata::map
