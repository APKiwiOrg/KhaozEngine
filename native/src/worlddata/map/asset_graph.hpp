#pragma once

#include "asset_manifest.hpp"
#include "map_text.hpp"

#include <cstddef>
#include <map>
#include <memory>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

class asset_request_draft;

class verified_asset_resource {
  public:
    [[nodiscard]] const asset_resource& declaration() const noexcept { return declaration_; }
    /// The verified length of the resource, whether or not its payload is held.
    [[nodiscard]] std::size_t byte_count() const noexcept { return byte_count_; }
    /// Empty for a kind that nothing decodes after the digest check.
    [[nodiscard]] std::span<const std::byte> payload() const noexcept { return payload_; }

  private:
    friend class asset_request_draft;
    asset_resource declaration_;
    std::vector<std::byte> payload_;
    std::size_t byte_count_ = 0;
};

/// Verified resources and manifest declarations, before typed payload expansion.
class asset_graph {
  public:
    [[nodiscard]] std::string_view hash() const noexcept { return hash_; }
    [[nodiscard]] std::span<const asset_reference* const> roots() const noexcept { return roots_; }
    [[nodiscard]] std::span<const asset_descriptor* const> assets() const noexcept { return sorted_assets_; }
    [[nodiscard]] std::size_t resource_count() const noexcept { return resources_.size(); }
    [[nodiscard]] const verified_asset_resource& resource_at(std::size_t index) const noexcept {
        return *resources_[index];
    }
    [[nodiscard]] const verified_asset_resource* find_resource(std::string_view id) const noexcept;
    [[nodiscard]] const asset_descriptor* find_asset(std::string_view id) const noexcept;

  private:
    friend class asset_request_draft;
    asset_graph() = default;
    void finish();

    using id_index = std::map<std::string_view, std::size_t, ordinal_less>;
    id_index resource_ids_;
    id_index asset_ids_;
    std::vector<std::unique_ptr<verified_asset_resource>> resources_;
    std::vector<std::unique_ptr<asset_descriptor>> assets_;
    std::vector<const asset_reference*> roots_;
    std::vector<const asset_descriptor*> sorted_assets_;
    std::string hash_;
};

} // namespace khaoz::worlddata::map
