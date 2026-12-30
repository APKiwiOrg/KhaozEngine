#pragma once

#include "asset_reference.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

struct asset_bounds {
    std::array<float, 3> minimum;
    std::array<float, 3> maximum;
};

struct asset_descriptor {
    std::string id;
    std::string mesh_resource_id;
    std::optional<std::string> collision_resource_id;
    std::optional<std::string> selection_resource_id;
    std::vector<std::string> support_resource_ids;
    std::vector<std::string> material_resource_ids;
    std::vector<std::string> lod_resource_ids;
    std::vector<std::string> light_resource_ids;
    float source_units_to_metres = 0;
    asset_bounds render_bounds{};
    std::optional<asset_bounds> lod_bounds;
    std::optional<asset_bounds> light_bounds;
    std::string source;
    std::string license;
    std::optional<std::string> category;
    bool textured = false;

    template <typename Visit> void for_each_reference(Visit&& visit) const {
        using enum asset_resource_kind;
        visit(mesh_resource_id, mesh);
        if (collision_resource_id)
            visit(*collision_resource_id, collider);
        if (selection_resource_id)
            visit(*selection_resource_id, selection);
        const auto list = [&](const std::vector<std::string>& ids, asset_resource_kind kind) {
            for (const auto& id : ids)
                visit(id, kind);
        };
        list(support_resource_ids, surface);
        list(material_resource_ids, material);
        list(lod_resource_ids, lod);
        list(light_resource_ids, light);
    }
};

struct asset_manifest {
    std::vector<asset_descriptor> assets;
    std::vector<asset_resource> resources;
    std::uint64_t entry_count = 0;
};

struct asset_entry_budget {
    std::uint64_t used = 0;
    std::optional<std::uint64_t> limit;

    [[nodiscard]] std::optional<refusal> add(std::uint64_t count) noexcept;
};

using asset_manifest_result = std::variant<asset_manifest, refusal>;

/// Entries count descriptors, resource declarations, descriptor references and authored dependencies.
[[nodiscard]] asset_manifest_result read_asset_manifest(std::span<const std::byte> bytes, std::string_view id,
                                                        asset_entry_budget entries = {}) noexcept;

} // namespace khaoz::worlddata::map
