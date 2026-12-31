#include "scene_foliage_kernel.hpp"

#include "answer_errors.hpp"
#include "effective_annotation_geometry.hpp"
#include "membership_cold_input.hpp"
#include "plant_dependencies.hpp"
#include "plant_ledger.hpp"
#include "plant_pose_geometry.hpp"
#include "plant_space.hpp"
#include "scene_capture_checks.hpp"
#include "surface_ranges.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <limits>
#include <new>

namespace khaoz::worlddata::map {
namespace {

constexpr effective_transform identity{0, 0, 0, 0, 1};
constexpr float frame_grid = 128.0F;
constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};

scene_dependency_key owner_key(const foliage::owner_ref& owner) noexcept {
    return {foliage::child_names[static_cast<std::size_t>(owner.kind)], owner.id};
}

template <typename Row>
const support_result* find_support(std::span<const Row> supported, std::string_view id) noexcept {
    const auto match = std::ranges::lower_bound(supported, id, ordinal_less{}, &Row::id);
    return match != supported.end() && match->id == id ? &match->answer.result : nullptr;
}

std::string_view supported_surface(const support_result& result) noexcept {
    if (result.status() == support_status::supported && result.face)
        return result.face->owner;
    if (result.status() == support_status::legacy_fallback && result.legacy)
        return result.legacy->patch.surface_id;
    return {};
}

plant_status missing(support_status status) noexcept {
    switch (status) {
    case support_status::no_support:
        return plant_status::missing_support;
    case support_status::missing_geometry:
        return plant_status::unavailable;
    case support_status::ambiguous:
        return plant_status::ambiguous;
    case support_status::capacity_exceeded:
        return plant_status::capacity_exceeded;
    case support_status::not_representable:
        return plant_status::not_representable;
    default:
        return plant_status::invalid;
    }
}

std::string_view legacy_floor(const fp::FpScope& scope, const map_effective_view& view, std::string_view id,
                              float_xz point) {
    const auto* surface = view.surface(id);
    if (!surface || surface->ground.role != static_cast<std::uint8_t>(surface_role::support_floor))
        return {};
    const auto unit = surface->ground.frame.lattice.cell_unit_metres;
    exact_value cell_size{};
    require(exact_value::make(unit.numerator, unit.denominator, cell_size));
    const auto location = plant_grid_coordinates(scope, *surface, cell_size.to_single()).locate(point);
    const auto slot_x = floor_slot(location.column);
    const auto slot_z = floor_slot(location.row);
    const auto* read = view.read({id, slot_x, slot_z});
    if (!read || read->status != surface_patch_status::present || !read->payload)
        return {};
    const auto& patch = read->payload->data();
    const auto x = location.column - 64 * slot_x - patch.rectangle.min_x;
    const auto z = location.row - 64 * slot_z - patch.rectangle.min_z;
    if (x < 0 || z < 0 || x >= patch.rectangle.width || z >= patch.rectangle.depth)
        return {};
    const auto row = static_cast<std::size_t>(z * patch.rectangle.width + x);
    const auto validated = validate_ground(surface->ground, *read->payload);
    const auto* shape = std::get_if<validated_ground>(&validated);
    if (!shape)
        return {};
    const auto present = (patch.presence[row / 64] >> (row % 64) & 1U) != 0;
    return present && shape->fallback(patch.cells[row]) ? id : std::string_view{};
}

} // namespace

void scene_foliage_kernel::build_clearance_owners(const fp::FpScope& scope, const effective_annotation_frames& frames) {
    if (!foliage_)
        return;
    const auto source = product_->context().source();
    const auto& placements = product_->seating();
    const auto& markers = product_->markers();
    const auto frame = [&](std::string_view kind, std::string_view key) {
        const auto* pose = frames.find(kind, key);
        return pose ? *pose : identity;
    };
    for (const auto& row : placements.placements)
        owner_rows_.try_emplace({"Placement", row.id}, owner_row{frame("Placement", row.id),
                                                                 find_support(std::span(placements.supports), row.id)});
    for (const auto& row : source.surfaces) {
        surface_ids_.insert(row.ground.id);
        owner_rows_.try_emplace({"Surface", row.ground.id}, owner_row{frame("Surface", row.ground.id), nullptr});
    }
    for (const auto& patch : source.patches)
        for (const auto& row : patch.patch->data().records)
            owner_rows_.try_emplace({"Record", row.id}, owner_row{frame("Record", row.id), nullptr});
    for (const auto& row : markers.markers) {
        auto pose = frame("Marker", row.value->id);
        pose.x = row.point.x.to_double(scope);
        pose.y = row.point.y.to_double(scope);
        pose.z = row.point.z.to_double(scope);
        pose.yaw_radians = row.yaw;
        owner_rows_.try_emplace({"Marker", row.value->id},
                                owner_row{pose, find_support(std::span(markers.supports), row.value->id)});
    }
    for (const auto& captured : foliage_->layers) {
        const auto& layer = *captured.description;
        auto& index = mask_layers_[layer.id];
        std::vector<foliage_bounds> bounds;
        for (const auto& binding : layer.owners)
            index.bindings.emplace(owner_key(binding.owner), &binding.support);
        for (const auto& mask : layer.masks) {
            const auto owner = owner_rows_.find(owner_key(mask.owner));
            if (owner == owner_rows_.end())
                continue;
            const auto door =
                mask.kind == foliage::clearance_kind::door ? std::optional(layer.door_clearance) : std::nullopt;
            bounds.push_back(foliage_proxy(scope, owner->second.pose, mask.footprint, door));
            index.masks.push_back(&mask);
        }
        index.spatial.build(bounds);
    }
}

std::string_view scene_foliage_kernel::stable_surface_id(std::string_view id) const noexcept {
    const auto found = surface_ids_.find(id);
    return found == surface_ids_.end() ? std::string_view{} : *found;
}

foliage_masks scene_foliage_kernel::masks_in(const foliage::layer& layer, foliage_bounds bounds) const {
    foliage_masks result;
    result.candidates = generation_->foliage_metadata().mask_candidates(layer.id, bounds);
    const auto index = mask_layers_.find(layer.id);
    if (index == mask_layers_.end())
        return result;
    auto hits = index->second.spatial.query(bounds).rows;
    std::ranges::sort(hits, [&](auto a, auto b) {
        const auto by_id = ordinal_compare(index->second.masks[a]->id, index->second.masks[b]->id);
        return by_id != 0 ? by_id < 0 : a < b;
    });
    result.rows.reserve(hits.size());
    for (const auto hit : hits) {
        const auto* mask = index->second.masks[hit];
        const auto& pose = owner_rows_.find(owner_key(mask->owner))->second.pose;
        result.rows.push_back({mask, {{pose.x, pose.y, pose.z, pose.yaw_radians, pose.scale}, {}}});
    }
    return result;
}

std::optional<plant_owner> scene_foliage_kernel::owner_for(const fp::FpScope& fp, const foliage::layer& layer,
                                                           scene_dependency_key key, const plant_limits& limits,
                                                           plant_work& work, plant_dependency_parts* dependencies,
                                                           plant_ledger* ledger) const {
    const auto found = owner_rows_.find(key);
    if (found == owner_rows_.end())
        return std::nullopt;
    const auto& owner = found->second;
    const auto& pose = owner.pose;
    plant_owner row{{pose.x, pose.y, pose.z, pose.yaw_radians, pose.scale}, {}, plant_status::missing_support};
    if (owner.support) {
        row.seat = stable_surface_id(supported_surface(*owner.support));
        row.refused = row.seat.empty() ? missing(owner.support->status()) : plant_status::complete;
        if (dependencies != nullptr)
            dependencies->add("owner-seat", key.kind, key.id, row.seat, owner.support->space.value_or(""),
                              plant_face_identity(*owner.support));
        return row;
    }
    const auto layer_row = mask_layers_.find(layer.id);
    if (layer_row == mask_layers_.end())
        return row;
    const auto binding_row = layer_row->second.bindings.find(key);
    if (binding_row == layer_row->second.bindings.end())
        return row;
    if (++work.prepare_scopes > limits.prepare_scopes) {
        row.refused = plant_status::capacity_exceeded;
        return row;
    }
    auto point = scene_value(resource_pose(pose).point(fp, {}));
    const auto x = point.x.to_single(), z = point.z.to_single();
    const auto frame = foliage_frame(x, z);
    const auto dx = x - static_cast<float>(frame.x) * frame_grid;
    const auto dz = z - static_cast<float>(frame.z) * frame_grid;
    const auto acquired = acquire({frame, {dx - 2, dz - 2}, {dx + 2, dz + 2}, {}, {}, roles, {}, limits_});
    if (const auto* error = std::get_if<refusal>(&acquired)) {
        if (error->reason == refusal_reason::out_of_memory)
            throw std::bad_alloc();
        row.refused = error->reason == refusal_reason::work_capacity_exceeded ? plant_status::capacity_exceeded
                                                                              : plant_status::unavailable;
        return row;
    }
    const auto& facts = *std::get<std::shared_ptr<const scoped_acquisition>>(acquired);
    const auto view = product_->bind_building_intent(facts.view());
    const membership_cold_view prepared(view);
    const exact_xz xz{point.x, point.z};
    plant_face_count compiled{work.faces, ledger};
    const membership_context_progress progress{
        &compiled,
        [](void* state, const validated_ground& ground, const cell_mask& cells) {
            static_cast<const plant_face_count*>(state)->add(count_faces(ground, cells));
        },
        [](void* state, std::size_t faces) {
            static_cast<const plant_face_count*>(state)->add(static_cast<std::int64_t>(faces));
        }};
    auto bounds =
        prepare_plant_bounds(fp, prepared, {xz, xz}, static_cast<std::size_t>(limits.faces - work.faces), progress);
    if (const auto* failure = std::get_if<plant_failure>(&bounds)) {
        if (failure->refusal == refusal_reason::out_of_memory)
            throw std::bad_alloc();
        row.refused = failure->status;
        return row;
    }
    const auto& shared = std::get<plant_bounds>(bounds).context;
    ++work.surface_queries;
    const auto& binding = *binding_row->second;
    const auto named = binding.kind == foliage::support_kind::surface;
    const auto y = named ? 0.0F : binding.reference_y;
    require(exact_value::from_single(y, point.y));
    const auto id = std::optional(binding.id);
    const support_request request{{frame, dx, y, dz},
                                  named ? id : std::nullopt,
                                  named ? std::nullopt : id,
                                  {},
                                  named ? 0.0F : binding.search_above,
                                  named ? 0.0F : binding.search_below,
                                  {}};
    const auto resolved = select_support(prepared, request, named, point, &shared);
    if (resolved.result.out_of_memory())
        throw std::bad_alloc();
    auto seat = supported_surface(resolved.result);
    if (named && seat.empty() && resolved.result.status() == support_status::no_support)
        seat = legacy_floor(fp, view, binding.id, {x, z});
    row.seat = stable_surface_id(seat);
    row.refused = row.seat.empty() ? missing(resolved.result.status()) : plant_status::complete;
    if (dependencies != nullptr) {
        dependencies->add("owner-binding", key.kind, key.id, plant_binding_digest(fp, binding));
        for (const auto& read : view.reads)
            if (read.status == surface_patch_status::present)
                dependencies->add("owner-patch", plant_patch_identity(read.key), read.digest);
        dependencies->add("owner-seat", key.kind, key.id, row.seat, resolved.result.space.value_or(""),
                          plant_face_identity(resolved.result));
    }
    return row;
}

} // namespace khaoz::worlddata::map
