#include "map_foliage_owners.hpp"

#include "effective_product.hpp"
#include "foliage.hpp"
#include "map_text.hpp"

#include <map>
#include <set>
#include <string>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;
using foliage::child_kind;
using foliage::reference_scope;
using ids = std::set<std::string_view, ordinal_less>;

struct owner_inventory {
    explicit owner_inventory(const effective_product& product) {
        const auto geometry = product.context().source();
        for (const auto& surface : geometry.surfaces)
            surfaces.try_emplace(surface.ground.id, static_cast<surface_role>(surface.ground.role));
        for (const auto& patch : geometry.patches)
            for (const auto& record : patch.patch->data().records)
                records.try_emplace(record.id, std::holds_alternative<space_record>(record.value));
        for (const auto& row : product.seating().placements)
            placements.insert(row.id);
        for (const auto& row : product.markers().markers)
            markers.insert(row.value->id);
    }

    bool exists(const foliage::owner_ref& owner) const {
        switch (owner.kind) {
        case child_kind::placement:
            return placements.contains(owner.id);
        case child_kind::surface:
            return surfaces.contains(owner.id);
        case child_kind::record:
            return records.contains(owner.id);
        case child_kind::marker:
            return markers.contains(owner.id);
        default:
            return false;
        }
    }

    void surface(std::string_view surface_id, std::string_view layer, std::string_view path) {
        const auto row = surfaces.find(surface_id);
        if (row != surfaces.end() && row->second == surface_role::support_floor)
            return;
        auto error = refusal(row == surfaces.end() ? reason::reference_missing : reason::reference_kind_mismatch)
                         .layer_id(layer)
                         .field_path(path)
                         .surface_id(surface_id)
                         .subject_kind("support surface");
        if (row != surfaces.end())
            error.enum_type("MapSurfaceRole").actual_integer(static_cast<std::uint8_t>(row->second));
        findings.push_back(std::move(error));
    }

    void binding(const foliage::binding& value, std::string_view layer, std::string_view path) {
        if (value.kind == foliage::support_kind::surface)
            return surface(value.id, layer, path);
        const auto row = records.find(value.id);
        if (row == records.end() || !row->second)
            findings.push_back(refusal(reason::reference_missing)
                                   .layer_id(layer)
                                   .field_path(path)
                                   .space_id(value.id)
                                   .subject_kind("support space"));
    }

    void owner(const foliage::owner_ref& value, std::string_view layer, std::string_view path) {
        const bool world = value.scope == reference_scope::world;
        if (world && exists(value))
            return;
        const bool valid_kind = value.kind == child_kind::placement || value.kind == child_kind::surface ||
                                value.kind == child_kind::record || value.kind == child_kind::marker;
        findings.push_back(refusal(!world        ? reason::authored_ownership_mismatch
                                   : !valid_kind ? reason::authored_reference_kind_invalid
                                                 : reason::reference_missing)
                               .layer_id(layer)
                               .field_path(path)
                               .entity_id(value.id)
                               .child_kind(foliage::child_names.at(static_cast<std::size_t>(value.kind)))
                               .reference_scope(static_cast<std::uint8_t>(value.scope))
                               .expected_reference_scope(static_cast<std::uint8_t>(reference_scope::world))
                               .subject_kind("foliage owner"));
    }

    template <typename Row>
    void owner_rows(std::span<const Row> rows, const foliage::layer& layer, std::string_view field) {
        for (std::size_t at = 0; at < rows.size(); ++at) {
            const auto& row = rows[at];
            const auto prefix = std::string(field).append("[").append(std::to_string(at)).append("]");
            owner(row.owner, layer.id, prefix + ".Owner");
            binding(row.support, layer.id, prefix + ".Support");
        }
    }

    std::map<std::string_view, surface_role, ordinal_less> surfaces;
    std::map<std::string_view, bool, ordinal_less> records;
    ids placements;
    ids markers;
    std::vector<refusal> findings;
};

} // namespace

std::optional<findings_refusal> effective_foliage_findings(const foliage::block& foliage,
                                                           const effective_product& product) {
    owner_inventory inventory(product);
    for (const auto& layer : foliage.layers) {
        inventory.binding(layer.support, layer.id, "Support");
        for (std::size_t at = 0; at < layer.ordinals.size(); ++at)
            inventory.surface(layer.ordinals[at].surface_id, layer.id,
                              "CompatibilityOrdinals[" + std::to_string(at) + "].SurfaceId");
        inventory.owner_rows(std::span(layer.masks), layer, "ExceptionMasks");
        inventory.owner_rows(std::span(layer.owners), layer, "OwnerSupports");
    }
    if (inventory.findings.empty())
        return std::nullopt;
    const auto first = inventory.findings.front();
    return findings_refusal{first, std::move(inventory.findings)};
}

} // namespace khaoz::worlddata::map
