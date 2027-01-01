#include "scene_plant_input.hpp"

#include "answer_errors.hpp"
#include "plant_dependencies.hpp"
#include "plant_raster.hpp"
#include "refusal_error.hpp"
#include "scene_capture_checks.hpp"

#include <algorithm>

namespace khaoz::worlddata::map {
namespace {

plant_failure scope_failure(const refusal& detail) noexcept {
    using enum refusal_reason;
    if (detail.reason == geometry_not_representable)
        return {plant_status::not_representable, detail.reason};
    if (detail.reason == work_capacity_exceeded || detail.reason == out_of_memory)
        return {plant_status::capacity_exceeded, detail.reason};
    const auto operation = detail.operation().view();
    const auto field = detail.field_path().view();
    if (operation == "PrepareBounds" || detail.reason == foliage_chunk_unavailable ||
        (detail.reason == patch_unavailable && !detail.has(refusal_field::record_id) && operation != "Patch") ||
        (detail.reason == acquisition_incomplete &&
         (field == "Scope.Roles" ||
          (detail.has(refusal_field::acquire_status) &&
           detail.acquire_status() == static_cast<std::uint8_t>(space_acquire_status::incomplete)))) ||
        (detail.reason == acquisition_contract_mismatch && (field == "Patch" || field == "Unavailable.Patch")) ||
        (detail.reason == schema_enum_unsupported && field == "Unavailable.Status"))
        return {plant_status::unavailable, detail.reason};
    return {plant_status::invalid, detail.reason};
}

} // namespace

const asset_graph& scene_plant_input::assets() const noexcept { return kernel_.generation_->assets().graph(); }

plant_failure scene_plant_input::prepare(const fp::FpScope& scope, plant_chunk_view& chunk, plant_work& work) {
    const auto rectangle = plant_chunk_rectangle(scope, chunk);
    if (!rectangle)
        return plant_status::not_representable;
    space_scope read;
    try {
        const auto floors = kernel_.floors_.floors_for(scope, *chunk.layer, chunk.chunk);
        const auto halo = 3.0 * floors.cell + 0.01 + floors.clearance;
        const foliage_bounds bounds{rectangle->min_x, rectangle->min_z, rectangle->max_x, rectangle->max_z};
        read = foliage_scope(bounds.padded(halo), kernel_.limits_);
    } catch (const not_exact&) {
        return plant_status::not_representable;
    } catch (const refusal_error&) {
        return plant_status::not_representable;
    }
    if (chunk.limits.prepare_scopes < 1)
        return plant_status::capacity_exceeded;
    ++work.prepare_scopes;
    try {
        if (source_) {
            view_ = kernel_.product_->bind_building_intent(*source_);
            view_.scope = read;
        } else {
            auto acquired = kernel_.acquire(read);
            if (const auto* failure = std::get_if<refusal>(&acquired))
                return scope_failure(*failure);
            acquired_ = std::get<std::shared_ptr<const scoped_acquisition>>(std::move(acquired));
            view_ = kernel_.product_->bind_building_intent(acquired_->view());
        }
        paint_ = kernel_.paint_for(read);
        for (const auto& target : paint_)
            regions_.insert(regions_.end(), target.regions.begin(), target.regions.end());
        if (chunk.layer->support.kind == foliage::support_kind::surface) {
            const auto surfaces = kernel_.declared_surfaces();
            const auto floor = std::ranges::find_if(surfaces, [&](const auto& row) {
                return row.ground.id == chunk.layer->support.id &&
                       row.ground.role == static_cast<std::uint8_t>(surface_role::support_floor);
            });
            if (floor != surfaces.end()) {
                declared_.front() = floor->ground.id;
                chunk.declared_floors = declared_;
            }
        }
        chunk.effective = &view_;
        chunk.paint_regions = regions_;
        if (chunk.dependencies != nullptr)
            describe_plant_support(*chunk.dependencies, scope, chunk, kernel_.density_digests(chunk.layer->id), paint_);
        return plant_status::complete;
    } catch (const limit_reached&) {
        return plant_status::capacity_exceeded;
    } catch (const not_exact&) {
        return plant_status::not_representable;
    } catch (const refusal_error& failure) {
        return scope_failure(failure.detail);
    } catch (const scene_refused& failure) {
        return failure.detail ? scope_failure(*failure.detail) : plant_failure{plant_status::not_representable};
    }
}

} // namespace khaoz::worlddata::map
