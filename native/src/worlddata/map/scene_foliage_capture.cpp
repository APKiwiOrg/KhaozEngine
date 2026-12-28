#include "scene_foliage_capture.hpp"

#include "answer_errors.hpp"
#include "member_name.hpp"
#include "prefab_set.hpp"
#include "root_surfaces.hpp"
#include "scene_metadata_bytes.hpp"

#include "common/fp_scope.hpp"

#include <limits>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

[[noreturn]] void reject_binding(refusal error) { throw scene_refused{scene_status::invalid, std::move(error)}; }

std::string name_of(const foliage::layer& layer, const foliage::chunk& chunk) {
    return std::string(layer.id) + "/" + std::to_string(chunk.key.x) + "/" + std::to_string(chunk.key.z);
}

std::int64_t checked_cell(std::int64_t slot, std::int32_t offset) {
    const auto value = signed_product(slot, slot_cells_per_side) + int128{offset};
    if (!fits_int64(value))
        throw not_exact(exact_status::overflow);
    return low_int64(value);
}

} // namespace

void require_scene_foliage(const map_root& root, const asset_graph& assets) {
    const auto* block = root.foliage();
    if (!block)
        return;
    std::map<std::string_view, std::int64_t, ordinal_less> roles;
    for (const auto& row : root.surfaces())
        if (row.id)
            roles.try_emplace(*row.id, row.role);
    std::set<std::string_view, ordinal_less> effective;
    if (const auto* block_set = root.prefabs()) {
        const auto& set = block_set->data();
        const auto add = [&](const prefab_binding& row) {
            if (!row.removed && row.child.kind == "Surface")
                effective.insert(row.world_id);
        };
        for (const auto& instance : set.instances)
            if (!instance.removed)
                for (const auto& row : instance.bindings.entries)
                    add(row);
        for (const auto& transfer : set.transfers)
            if (!transfer.retired)
                add(transfer.binding);
        for (const auto& attachment : set.attachments)
            if (!attachment.retired)
                for (const auto& child : attachment.children)
                    if (child.local_child.kind == "Surface")
                        effective.insert(child.world_id);
    }
    for (const auto& layer : block->layers) {
        const auto require_surface = [&](std::string_view id, refusal_text field,
                                         std::optional<std::int32_t> index = {}) {
            if (id.empty())
                return;
            const auto role = roles.find(id);
            if (role != roles.end() && role->second == static_cast<std::int64_t>(surface_role::support_floor))
                return;
            if (role == roles.end() && effective.contains(id))
                return;
            auto detail = refusal(role == roles.end() ? reason::reference_missing : reason::reference_kind_mismatch)
                              .layer_id(layer.id)
                              .surface_id(id)
                              .field_path(field);
            if (role != roles.end())
                detail.actual_integer(role->second).enum_type("MapSurfaceRole");
            if (index)
                detail.index(*index);
            reject_binding(std::move(detail));
        };
        for (std::size_t index = 0; index < layer.models.size(); ++index) {
            const auto& row = layer.models[index];
            if (!assets.find_asset(row.asset_id))
                reject_binding(refusal(reason::reference_missing)
                                   .layer_id(layer.id)
                                   .asset_id(row.asset_id)
                                   .index(static_cast<std::int32_t>(index))
                                   .field_path(indexed_path("Models", static_cast<std::int32_t>(index), ".AssetId")));
        }
        for (std::size_t index = 0; index < layer.materials.size(); ++index) {
            const auto& row = layer.materials[index];
            const auto* resource = assets.find_resource(row.resource_id);
            if (!resource || resource->declaration().kind != asset_resource_kind::material) {
                auto detail =
                    refusal(resource ? reason::reference_kind_mismatch : reason::reference_missing)
                        .layer_id(layer.id)
                        .resource_id(row.resource_id)
                        .index(static_cast<std::int32_t>(index))
                        .actual_integer(row.id)
                        .field_path(indexed_path("Materials", static_cast<std::int32_t>(index), ".ResourceId"))
                        .expected_resource_kind(static_cast<std::uint8_t>(asset_resource_kind::material));
                if (resource)
                    detail.actual_resource_kind(static_cast<std::uint8_t>(resource->declaration().kind));
                reject_binding(std::move(detail));
            }
        }
        for (std::size_t index = 0; index < layer.rules.size(); ++index) {
            const auto& row = layer.rules[index];
            if (!assets.find_asset(row.asset_id))
                reject_binding(
                    refusal(reason::reference_missing)
                        .layer_id(layer.id)
                        .asset_id(row.asset_id)
                        .entity_id(row.id)
                        .index(static_cast<std::int32_t>(index))
                        .field_path(indexed_path("ClearanceRules", static_cast<std::int32_t>(index), ".AssetId")));
        }
        if (layer.support.kind == foliage::support_kind::surface)
            require_surface(layer.support.id, "Support.SurfaceId");
        for (std::int32_t index = 0; index < static_cast<std::int32_t>(layer.owners.size()); ++index) {
            const auto& row = layer.owners[static_cast<std::size_t>(index)];
            if (row.support.kind == foliage::support_kind::surface)
                require_surface(row.support.id, indexed_path("OwnerSupports", index, ".Support.SurfaceId"), index);
        }
        for (std::int32_t index = 0; index < static_cast<std::int32_t>(layer.masks.size()); ++index) {
            const auto& row = layer.masks[static_cast<std::size_t>(index)];
            if (row.support.kind == foliage::support_kind::surface)
                require_surface(row.support.id, indexed_path("ExceptionMasks", index, ".Support.SurfaceId"), index);
        }
        for (std::int32_t index = 0; index < static_cast<std::int32_t>(layer.ordinals.size()); ++index) {
            const auto& row = layer.ordinals[static_cast<std::size_t>(index)];
            require_surface(row.surface_id, indexed_path("CompatibilityOrdinals", index, ".SurfaceId"), index);
        }
    }
}

bool scene_foliage_capture::folded_less::operator()(std::string_view left, std::string_view right) const {
    return member_name_before(left, right);
}

scene_foliage_capture::scene_foliage_capture(const foliage::block* block, const asset_graph& assets,
                                             scene_owners& output, scene_scan& scan)
    : block_(block), assets_(assets), output_(output), scan_(scan) {
    if (!block_)
        return;
    for (std::size_t index = 0; index < block_->layers.size(); ++index) {
        const auto& layer = block_->layers[index];
        for (const auto& rule : layer.rules)
            clearance_[rule.asset_id][rule.placement_tag.value_or("")].insert(index);
        for (const auto& mask : layer.masks)
            ++masks_[{foliage::child_names[static_cast<std::size_t>(mask.owner.kind)], mask.owner.id}][index];
        for (const auto& owner : layer.owners)
            exceptional_.insert({foliage::child_names[static_cast<std::size_t>(owner.owner.kind)], owner.owner.id});
    }
}

void scene_foliage_capture::add_floor(std::string_view id, std::uint8_t role, lattice_rect cells,
                                      const ground_frame& frame, const effective_transform& pose) {
    if (!block_ || role != static_cast<std::uint8_t>(surface_role::support_floor))
        return;
    require(scan_.retain(256U + 2U * utf16_length(id)));
    const fp::FpScope scope;
    const resource_pose world(pose);
    for (const auto x : {cells.min_x, cells.max_x})
        for (const auto z : {cells.min_z, cells.max_z}) {
            exact_xz local{};
            require(frame_world(frame, {x, z, 1}, local));
            (void)scene_value(world.point(scope, {local.x, {}, local.z}));
        }
}

void scene_foliage_capture::exceptional(scene_dependency_key owner) {
    if (!exceptional_.contains(owner))
        return;
    require(scan_.retain_bytes(128U + 2U * utf16_length(owner.id)));
    if (!captured_poses_.insert(output_.key(owner)).second)
        reject(refusal(reason::identity_duplicate).entity_id(owner.id).child_kind(owner.kind));
}

void scene_foliage_capture::add_owner(scene_dependency_key owner, const prefab_placement* placed) {
    if (!block_)
        return;
    layer_rows layers;
    if (placed && placed->asset_id) {
        const auto rules = clearance_.find(*placed->asset_id);
        if (rules != clearance_.end()) {
            const auto include = [&](std::string_view tag) {
                const auto found = rules->second.find(tag);
                if (found != rules->second.end())
                    layers.insert(found->second.begin(), found->second.end());
            };
            include("");
            for (const auto tag : placed->tags)
                include(tag);
        }
    }
    const auto masks = masks_.find(owner);
    if (masks != masks_.end())
        for (const auto& [layer, count] : masks->second)
            layers.insert(layer);
    for (const auto index : layers) {
        if (masks != masks_.end()) {
            const auto count = masks->second.find(index);
            if (count != masks->second.end())
                for (std::size_t row = 0; row < count->second; ++row)
                    require(scan_.retain(96));
        }
        const auto& layer = block_->layers[index];
        require(scan_.retain(192U + 2U * (utf16_length(layer.id) + utf16_length(owner.id))));
    }
}

void scene_foliage_capture::add_child(const prefab_child& child, const effective_transform& pose) {
    if (!block_)
        return;
    if (const auto* surface = std::get_if<prefab_surface_child>(&child.value)) {
        const auto& frame = surface->surface.frame;
        const ground_frame ground{
            {frame.cell_unit, frame.height_unit,
             frame.row_direction == "NegativeZ" ? row_direction::negative_z : row_direction::positive_z},
            0};
        const auto role = surface->surface.role == "SupportFloor" ? surface_role::support_floor : surface_role::ceiling;
        for (const auto& patch : surface->patches) {
            const auto& row = patch.data();
            const auto& rect = row.rectangle;
            const auto x = checked_cell(row.key.slot_x, rect.min_x);
            const auto z = checked_cell(row.key.slot_z, rect.min_z);
            const auto max_x = checked_cell(row.key.slot_x, rect.min_x + rect.width);
            const auto max_z = checked_cell(row.key.slot_z, rect.min_z + rect.depth);
            add_floor(surface->surface.id, static_cast<std::uint8_t>(role), {x, z, max_x, max_z}, ground, pose);
        }
    }
    const scene_dependency_key owner{child.key.kind, child.key.key};
    const auto* placed = std::get_if<prefab_placement>(&child.value);
    const auto* marker = std::get_if<prefab_marker>(&child.value);
    if (marker) {
        const fp::FpScope scope;
        exact_point point{};
        require(exact_value::from_single(marker->position.x, point.x));
        require(exact_value::from_single(marker->position.y, point.y));
        require(exact_value::from_single(marker->position.z, point.z));
        (void)scene_value(resource_pose(pose).point(scope, point));
    }
    if ((placed && placed->y) || (marker && marker->height_mode != "Support"))
        exceptional(owner);
    add_owner(owner, placed);
}

void scene_foliage_capture::add_native(scene_dependency_key owner, const effective_transform&) {
    if (!block_)
        return;
    exceptional(owner);
    add_owner(owner, nullptr);
}

void scene_foliage_capture::publish_rows() {
    if (!block_)
        return;
    for (const auto& layer : block_->layers) {
        require(scan_.retain(static_cast<std::uint64_t>(scene_value(scene_foliage_bytes(layer)))));
        for (const auto& model : layer.models)
            output_.required_assets.insert(output_.text(model.asset_id));
        std::optional<double> radius;
        for (std::size_t index = 0; index < layer.chunks.size(); ++index) {
            const auto& chunk = layer.chunks[index];
            if (!radius)
                radius = scene_value(scene_foliage_radius(layer, assets_));
            const auto bounds = scene_value(scene_foliage_bounds(layer, chunk.key, *radius));
            const auto id = name_of(layer, chunk);
            require(scan_.retain(id.size() + 64U));
            map_tile_coord storage{};
            if (chunk.index < layer.stored_chunks.size()) {
                const auto owner = layer.stored_chunks[chunk.index].owner_region;
                storage = {owner.x, owner.z};
            }
            output_.add_native({"Foliage", id}, storage, bounds, hex_text(chunk.sha256));
            output_.foliage_chunks.try_emplace(output_.text(id), &layer, chunk.key);
        }
    }
}

void scene_foliage_capture::finish() {
    if (!block_ || block_->stored)
        return;
    std::uint64_t bytes = 0;
    for (const auto& layer : block_->layers)
        bytes += 40U * layer.chunks.size();
    require(scan_.retain_bytes(bytes));
}

} // namespace khaoz::worlddata::map
