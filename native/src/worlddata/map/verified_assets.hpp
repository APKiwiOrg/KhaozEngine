#pragma once

#include "asset_graph.hpp"
#include "prefab_asset.hpp"
#include "refusal_findings.hpp"
#include "support_payload.hpp"

namespace khaoz::worlddata::map {

class verified_assets;
using verified_assets_result = std::variant<std::shared_ptr<const verified_assets>, refusal, findings_refusal>;

/// An immutable resource graph and its admitted typed attachments and prefab definitions.
class verified_assets {
  public:
    [[nodiscard]] const asset_graph& graph() const noexcept { return *graph_; }
    [[nodiscard]] const prefab_asset* find_prefab(std::string_view id) const noexcept;
    [[nodiscard]] const support_payload* find_support(std::string_view id) const noexcept;
    [[nodiscard]] const prefab_light* find_light(std::string_view id) const noexcept;
    [[nodiscard]] bool owns(const prefab_asset& asset) const noexcept;
    [[nodiscard]] const refusal* materialization_failure(const prefab_asset& asset) const noexcept;

  private:
    friend verified_assets_result verify_assets(std::shared_ptr<const asset_graph>) noexcept;

    explicit verified_assets(std::shared_ptr<const asset_graph> graph) : graph_(std::move(graph)) {}

    template <typename T>
    using payload_index = std::map<std::string_view, std::unique_ptr<const payload_file<T>>, ordinal_less>;
    std::shared_ptr<const asset_graph> graph_;
    payload_index<prefab_asset> prefabs_;
    payload_index<support_payload> supports_;
    payload_index<prefab_light> lights_;
    std::map<const prefab_asset*, refusal> materialization_failures_;
};

[[nodiscard]] refusal typed_attachment_refusal(const asset_graph& graph, std::string_view id,
                                               asset_resource_kind kind) noexcept;

/// Publishes a typed closure only after the managed registration-order checks have passed.
[[nodiscard]] verified_assets_result verify_assets(std::shared_ptr<const asset_graph> graph) noexcept;

} // namespace khaoz::worlddata::map
