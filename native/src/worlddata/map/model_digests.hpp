#pragma once

#include "folder_budget.hpp"
#include "prefab_records.hpp"
#include "verified_assets.hpp"

#include <map>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::fp {
class FpScope;
}

namespace khaoz::worlddata::map {

/// A file that a model brings its floors or its light from. The id is a part of their names in the world.
struct model_file {
    std::string_view id;
    std::string_view sha256;
};

struct model_attachments {
    std::span<const model_file> supports;
    std::span<const model_file> lights;
};

/// The boxes, reach, floors and lights that decide into which squares a model reaches.
[[nodiscard]] std::string model_boxes_digest(const fp::FpScope& scope, const asset_descriptor& asset, double radius,
                                             model_attachments attached);
/// The size, collider and floors of a model that a path can meet.
[[nodiscard]] std::string model_solid_digest(const fp::FpScope& scope, const asset_descriptor& asset,
                                             std::optional<std::string_view> collider,
                                             std::span<const model_file> supports);

/// Gives the work the model of each placement that a prefab file has.
template <typename Work> void each_model(const prefab_asset& prefab, const Work& work) {
    for (const auto& child : prefab.children)
        if (const auto* placement = std::get_if<prefab_placement>(&child.value);
            placement != nullptr && placement->asset_id && !placement->asset_id->empty())
            work(*placement->asset_id);
}

/// The digests of the models that a map uses. Each asset is hashed once. The budget is charged for what a hash takes
/// while it runs and for the digests as long as this lives.
class model_digests {
  public:
    model_digests(const fp::FpScope& scope, const verified_assets& assets, folder_budget& budget) noexcept
        : scope_(scope), assets_(assets), budget_(budget), kept_(budget) {}

    [[nodiscard]] const std::string& asset_boxes(std::string_view id);
    [[nodiscard]] const std::string& asset_solid(std::string_view id);
    [[nodiscard]] std::string prefab_boxes(std::string_view id);
    [[nodiscard]] std::string prefab_solid(std::string_view id);

  private:
    using digests = std::map<std::string, std::string, ordinal_less>;

    [[nodiscard]] const asset_descriptor& asset(std::string_view id) const;
    [[nodiscard]] const prefab_asset& prefab(std::string_view id) const;
    [[nodiscard]] std::string_view resource_sha256(std::string_view id) const;
    [[nodiscard]] std::vector<model_file> files_of(const std::vector<std::string>& ids) const;
    [[nodiscard]] double radius(const asset_descriptor& asset) const;
    /// The models of the placements that a prefab file has, each once.
    [[nodiscard]] static std::vector<std::string_view> assets_in(const prefab_asset& prefab);
    [[nodiscard]] static std::uint64_t prefab_room(const prefab_asset& prefab);
    const std::string& keep(digests& all, std::string_view id, std::string digest);

    const fp::FpScope& scope_;
    const verified_assets& assets_;
    folder_budget& budget_;
    growing_room kept_;
    digests boxes_;
    digests solids_;
};

} // namespace khaoz::worlddata::map
