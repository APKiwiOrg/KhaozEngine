#include "scene_foliage_capture.hpp"

#include "answer_errors.hpp"
#include "prefab_set.hpp"
#include "root_surfaces.hpp"
#include "scene_metadata_bytes.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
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

scene_foliage_capture::scene_foliage_capture(const foliage::block* block, const asset_graph& assets,
                                             scene_owners& output, scene_scan& scan, scene_foliage_metadata& metadata,
                                             std::uint64_t rule_limit)
    : block_(block), assets_(assets), output_(output), scan_(scan), metadata_(metadata), rule_limit_(rule_limit) {
    if (!block_)
        return;
    layer_bounds_.resize(block_->layers.size());
    for (std::size_t index = 0; index < block_->layers.size(); ++index) {
        const auto& layer = block_->layers[index];
        auto& supports = metadata_.layers_[layer.id].supports;
        const auto append = [&](foliage_owner_support& owner, const foliage::binding& binding) {
            if (!binding.id.empty())
                owner.dependencies.push_back(
                    {binding.kind == foliage::support_kind::surface ? "Surface" : "Record", binding.id});
        };
        for (const auto& rule : layer.rules)
            clearance_[rule.asset_id][rule.placement_tag.value_or("")][index].push_back(&rule);
        for (const auto& row : layer.owners) {
            const scene_dependency_key owner{foliage::child_names[static_cast<std::size_t>(row.owner.kind)],
                                             row.owner.id};
            auto& target = supports[owner];
            target.has_seat = true;
            append(target, row.support);
            exceptional_.insert(owner);
        }
        for (const auto& mask : layer.masks) {
            const scene_dependency_key owner{foliage::child_names[static_cast<std::size_t>(mask.owner.kind)],
                                             mask.owner.id};
            masks_[owner][index].push_back(&mask);
            append(supports[owner], mask.support);
        }
    }
}

void scene_foliage_capture::add_floor(std::string_view id, std::uint8_t role, lattice_rect cells,
                                      const ground_frame& frame, const effective_transform& pose) {
    if (!block_ || role != static_cast<std::uint8_t>(surface_role::support_floor))
        return;
    require(scan_.retain(256U + 2U * utf16_length(id)));
    const fp::FpScope scope;
    const resource_pose world(pose);
    const auto corner = [&](std::int64_t x, std::int64_t z) {
        exact_xz local{};
        require(frame_world(frame, {x, z, 1}, local));
        const auto point = scene_value(world.point(scope, {local.x, {}, local.z}));
        return exact_xz{point.x, point.z};
    };
    const auto first = corner(cells.min_x, cells.min_z);
    membership_rect bounds{first, first};
    for (const auto point :
         {corner(cells.min_x, cells.max_z), corner(cells.max_x, cells.min_z), corner(cells.max_x, cells.max_z)}) {
        bounds.minimum.x = std::min(bounds.minimum.x, point.x);
        bounds.minimum.z = std::min(bounds.minimum.z, point.z);
        bounds.maximum.x = std::max(bounds.maximum.x, point.x);
        bounds.maximum.z = std::max(bounds.maximum.z, point.z);
    }
    const auto kept = output_.text(id);
    metadata_.floors_.push_back({kept, frame});
    floor_bounds_.push_back(foliage_envelope(scope, bounds));
    metadata_.poses_.try_emplace(kept, pose);
}

void scene_foliage_capture::exceptional(scene_dependency_key owner, const effective_transform& pose) {
    if (!exceptional_.contains(owner))
        return;
    require(scan_.retain_bytes(128U + 2U * utf16_length(owner.id)));
    if (!metadata_.exceptions_.try_emplace(output_.key(owner), pose).second)
        reject(refusal(reason::identity_duplicate).entity_id(owner.id).child_kind(owner.kind));
}

void scene_foliage_capture::add_owner(const fp::FpScope& scope, scene_dependency_key owner,
                                      const prefab_placement* placed, const effective_transform& pose) {
    layer_rows<foliage::rule> matched_rules;
    const auto add = [](std::optional<foliage_bounds>& current, foliage_bounds next) {
        current = current ? current->united(next) : next;
    };
    const auto projected = [&](std::size_t layer, foliage::clearance_kind kind, foliage::rect rectangle) {
        const auto door =
            kind == foliage::clearance_kind::door ? std::optional(block_->layers[layer].door_clearance) : std::nullopt;
        return foliage_proxy(scope, pose, rectangle, door);
    };
    if (placed && placed->asset_id)
        visit_foliage_rules(clearance_, *placed->asset_id, placed->tags, [&](const auto& matched) {
            for (const auto& [layer, rows] : matched) {
                if (rows.size() > rule_limit_ - rule_checks_)
                    reject(refusal(reason::work_capacity_exceeded)
                               .budget("MaxFoliageRuleChecks")
                               .actual_count(static_cast<std::int64_t>(rule_limit_ + 1))
                               .limit(static_cast<std::int64_t>(rule_limit_)));
                rule_checks_ += rows.size();
                auto& match_list = matched_rules[layer];
                match_list.insert(match_list.end(), rows.begin(), rows.end());
            }
        });
    const auto masks = masks_.find(owner);
    if (masks != masks_.end())
        for (const auto& [layer, rows] : masks->second)
            matched_rules.try_emplace(layer);
    for (const auto& [index, rules] : matched_rules) {
        std::optional<foliage_bounds> proxy;
        for (const auto* rule : rules)
            add(proxy, projected(index, rule->kind, rule->footprint));
        auto& bounds = layer_bounds_[index];
        if (masks != masks_.end())
            if (const auto found = masks->second.find(index); found != masks->second.end())
                for (const auto* mask : found->second) {
                    const auto projected_mask = projected(index, mask->kind, mask->footprint);
                    add(proxy, projected_mask);
                    require(scan_.retain(96));
                    bounds.masks.push_back(projected_mask);
                }
        if (!proxy)
            continue;
        const auto& layer = block_->layers[index];
        require(scan_.retain(192U + 2U * (utf16_length(layer.id) + utf16_length(owner.id))));
        const auto key = output_.key(owner);
        metadata_.layers_.find(layer.id)->second.owners.push_back(key);
        bounds.owners.push_back(*proxy);
        if (placed) {
            const auto [entry, fresh] = placement_indices_.try_emplace(key, placement_bounds_.size());
            if (fresh) {
                metadata_.placements_.push_back(key);
                placement_bounds_.push_back(*proxy);
            } else {
                auto& prior = placement_bounds_[entry->second];
                prior = prior.united(*proxy);
            }
        }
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
    const fp::FpScope scope;
    auto owner_pose = pose;
    if (marker) {
        exact_point point{};
        require(exact_value::from_single(marker->position.x, point.x));
        require(exact_value::from_single(marker->position.y, point.y));
        require(exact_value::from_single(marker->position.z, point.z));
        const auto world = scene_value(resource_pose(pose).point(scope, point));
        owner_pose = {world.x.to_double(scope), world.y.to_double(scope), world.z.to_double(scope),
                      pose.yaw_radians + static_cast<double>(marker->yaw_radians), pose.scale};
    }
    if ((placed && placed->y) || (marker && marker->height_mode != "Support"))
        exceptional(owner, owner_pose);
    add_owner(scope, owner, placed, owner_pose);
}

void scene_foliage_capture::add_native(scene_dependency_key owner, const effective_transform& pose) {
    if (!block_)
        return;
    const fp::FpScope scope;
    exceptional(owner, pose);
    add_owner(scope, owner, nullptr, pose);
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
    if (!block_)
        return;
    if (!block_->stored) {
        std::uint64_t bytes = 0;
        for (const auto& layer : block_->layers)
            bytes += 40U * layer.chunks.size();
        require(scan_.retain_bytes(bytes));
    }
    metadata_.rule_checks_ = rule_checks_;
    metadata_.floor_index_.build(floor_bounds_);
    metadata_.placement_index_.build(placement_bounds_);
    for (std::size_t index = 0; index < block_->layers.size(); ++index) {
        auto& retained = metadata_.layers_.find(block_->layers[index].id)->second;
        retained.owner_index.build(layer_bounds_[index].owners);
        retained.mask_index.build(layer_bounds_[index].masks);
    }
}

} // namespace khaoz::worlddata::map
