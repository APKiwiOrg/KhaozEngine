#include "effective_product_paint.hpp"

#include "effective_acquire.hpp"
#include "effective_annotation_geometry.hpp"
#include "effective_source_geometry.hpp"
#include "map_text.hpp"
#include "scene_surface_admission.hpp"
#include "surface_ranges.hpp"

#include "common/fp_scope.hpp"

#include <array>
#include <cmath>
#include <limits>
#include <map>
#include <set>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

constexpr std::array paint_roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
constexpr std::int64_t grid = 128;

exact_value anchor_of(std::int16_t frame) {
    exact_value anchor;
    require_annotation_exact(exact_value::make(frame * grid, 1, anchor));
    return anchor;
}

float outward(std::int64_t value, exact_value anchor, bool lower) {
    exact_value coordinate;
    exact_value shift;
    require_annotation_exact(exact_value::make(value, 1, coordinate));
    require_annotation_exact(coordinate.subtract(anchor, shift));
    const auto number = shift.to_single();
    const auto order = exact_annotation_value(number) <=> shift;
    if (lower && order > 0)
        return std::nextafter(number, -std::numeric_limits<float>::infinity());
    if (!lower && order < 0)
        return std::nextafter(number, std::numeric_limits<float>::infinity());
    return number;
}

bool partial_paint(const effective_surface& row) {
    return row.pose && row.ground.role == static_cast<std::uint8_t>(surface_role::paint_override);
}

/// The rectangle of all patches, or of the partial paint alone. Paint changes nothing beside its own patches.
space_scope complete_scope(const fp::FpScope& scope, const map_effective_view& view, const space_query_limits& limits,
                           bool paint_only) {
    space_scope result{{}, {}, {}, {}, {}, paint_roles, {}, limits};
    if (view.reads.empty())
        return result;
    membership_rect bounds{};
    bool first = true;
    for (const auto& read : view.reads) {
        const auto* surface = view.surface(read.key.surface_id);
        if (!surface)
            reject(refusal(refusal_reason::reference_missing).surface_id(read.key.surface_id));
        if (paint_only && !partial_paint(*surface))
            continue;
        surface_slot_rect cells{};
        require_annotation_exact(patch_cells(read.payload->data(), cells));
        const auto pose = surface->pose ? std::optional(pose_of(*surface->pose)) : std::nullopt;
        const std::array<lattice_address, 4> corners{{{cells.min_x, cells.min_z, 1},
                                                      {cells.max_x, cells.min_z, 1},
                                                      {cells.max_x, cells.max_z, 1},
                                                      {cells.min_x, cells.max_z, 1}}};
        for (const auto address : corners) {
            const auto point =
                annotation_geometry(surface_vertex(scope, surface->ground.frame, pose ? &*pose : nullptr, address));
            if (first) {
                first = false;
                bounds = {point, point};
                result.frame = {annotation_frame_index(point.x), annotation_frame_index(point.z)};
            }
            bounds.minimum.x = std::min(bounds.minimum.x, point.x);
            bounds.minimum.z = std::min(bounds.minimum.z, point.z);
            bounds.maximum.x = std::max(bounds.maximum.x, point.x);
            bounds.maximum.z = std::max(bounds.maximum.z, point.z);
        }
    }
    result.minimum = {outward(bounds.minimum.x.floor(), anchor_of(result.frame.x), true),
                      outward(bounds.minimum.z.floor(), anchor_of(result.frame.z), true)};
    result.maximum = {outward(bounds.maximum.x.ceiling(), anchor_of(result.frame.x), false),
                      outward(bounds.maximum.z.ceiling(), anchor_of(result.frame.z), false)};
    return result;
}

class paint_target_rows {
  public:
    explicit paint_target_rows(const map_effective_view& view) : view_(view) {
        for (const auto& row : view.surfaces)
            if (row.paint_target && partial_paint(row))
                sources_[*row.paint_target].push_back(&row);
    }

    map_effective_view select(std::string_view target, std::vector<effective_surface>& surfaces,
                              std::vector<space_patch_read>& reads) const {
        if (const auto* surface = view_.surface(target))
            surfaces.push_back(*surface);
        if (const auto sources = sources_.find(target); sources != sources_.end())
            for (const auto* row : sources->second)
                if (row->ground.id != target)
                    surfaces.push_back(*row);
        std::ranges::sort(surfaces, ordinal_less{}, [](const auto& row) { return row.ground.id; });
        for (const auto& row : surfaces) {
            const auto range = std::ranges::equal_range(view_.reads, row.ground.id, ordinal_less{},
                                                        [](const auto& read) { return read.key.surface_id; });
            reads.insert(reads.end(), range.begin(), range.end());
        }
        auto result = view_;
        result.surfaces = surfaces;
        result.surfaces_by_id = {};
        result.reads = reads;
        return result;
    }

  private:
    const map_effective_view& view_;
    std::map<std::string_view, std::vector<const effective_surface*>, ordinal_less> sources_;
};

effective_product_paint_result compile_targets(const map_effective_view& view,
                                               const std::set<std::string_view, ordinal_less>& targets,
                                               const space_query_limits& limits, std::size_t prepared_bytes,
                                               paint_face_work* scene_faces, scene_surface_admission* admission,
                                               const refusal* capacity = nullptr) {
    std::vector<paint_region_set> regions;
    regions.reserve(targets.size());
    std::optional<paint_target_rows> index;
    const auto present = std::ranges::count(view.reads, surface_patch_status::present, &space_patch_read::status);
    const auto input_rows = view.surfaces.size() + static_cast<std::size_t>(present);
    std::size_t retained = 0;
    for (const auto target : targets) {
        if (admission)
            admission->before_paint_target(target);
        std::vector<effective_surface> surfaces;
        std::vector<space_patch_read> reads;
        // The first target checks role and priority across the original window.
        if (!regions.empty() && !index)
            index.emplace(view);
        const auto selected = index ? index->select(target, surfaces, reads) : view;
        auto result = compile_paint_regions(selected, target, limits.refinement.value_or(space_refinement_limits{}),
                                            {capacity, prepared_bytes, retained, input_rows, scene_faces});
        if (auto* set = std::get_if<paint_region_set>(&result)) {
            retained += set->retained_bytes;
            regions.push_back(std::move(*set));
        } else if (auto* error = std::get_if<paint_capacity_refusal>(&result))
            return std::move(*error);
        else if (auto* failure = std::get_if<refusal>(&result))
            return std::move(*failure);
        else
            return refusal(refusal_reason::prefab_state_unreadable);
    }
    return regions;
}

} // namespace

effective_product_paint_result compile_effective_paint(const sealed_effective_context& context,
                                                       const effective_product_source& source,
                                                       const space_query_limits& limits, std::size_t prepared_bytes,
                                                       paint_face_work* scene_faces,
                                                       scene_surface_admission* admission) noexcept {
    try {
        const auto input = context.source();
        std::optional<scene_acquisition_admission::workspace> workspace;
        if (admission && admission->shared()) {
            workspace.emplace(admission->shared()->begin());
            workspace->reserve(64U * input.surfaces.size() + 64U * input.patches.size());
        }
        std::set<std::string_view, ordinal_less> targets;
        std::set<std::string_view, ordinal_less> discovery;
        for (const auto& row : input.surfaces)
            if (partial_paint(row)) {
                if (!row.paint_target)
                    return refusal(refusal_reason::prefab_paint_target_required).surface_id(row.ground.id);
                targets.insert(*row.paint_target);
                discovery.insert(row.ground.id);
                discovery.insert(*row.paint_target);
            }
        if (targets.empty())
            return std::vector<paint_region_set>{};
        std::vector<space_patch_read> reads;
        reads.reserve(input.patches.size());
        for (const auto& row : input.patches)
            reads.push_back({row.patch->data().key, surface_patch_status::present, row.patch, row.digest});
        map_effective_view complete{};
        complete.surfaces = input.surfaces;
        complete.reads = reads;
        complete.has_effective_context = true;
        complete.lists_every_surface = true;
        const auto by_id = order_surfaces(complete);
        complete.surfaces_by_id = by_id;
        const fp::FpScope scope;
        const auto* composed = std::get_if<composed_source>(&source);
        complete.scope = complete_scope(scope, complete, limits, composed != nullptr);
        if (composed) {
            if (admission)
                admission->before_scope(complete.scope);
            const std::vector<std::string_view> selected(discovery.begin(), discovery.end());
            const std::array lens{input.digest};
            const auto window =
                acquire_effective(*composed,
                                  {.scope = complete.scope,
                                   .asset_sha256 = lens,
                                   .query_policy_version = 2,
                                   .build_policy_version = 2,
                                   .scene_workspace = workspace ? &*workspace : nullptr,
                                   .ground_alone = true},
                                  {.discovery_surfaces = std::span(selected),
                                   .scene_admission = admission ? admission->shared() : nullptr,
                                   .payloads = admission ? admission->payloads() : surface_payload_observer{}});
            if (const auto* error = std::get_if<refusal>(&window))
                return *error;
            const auto* read = std::get_if<std::shared_ptr<const scoped_acquisition>>(&window);
            if (!read)
                return refusal(refusal_reason::prefab_state_unreadable);
            const auto& acquired = **read;
            const auto& capacity = acquired.capacity();
            return compile_targets(acquired.view(), targets, limits, prepared_bytes, scene_faces, admission,
                                   capacity ? &*capacity : nullptr);
        }
        return compile_targets(complete, targets, limits, prepared_bytes, scene_faces, admission);
    } catch (refusal_error& error) {
        return std::move(error.detail);
    } catch (const std::bad_alloc&) {
        return refusal(refusal_reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(refusal_reason::out_of_memory);
    }
}

} // namespace khaoz::worlddata::map
