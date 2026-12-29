#include "effective_seats.hpp"

#include "scene_surface_admission.hpp"

#include "effective_acquire.hpp"
#include "effective_annotation_geometry.hpp"

#include <array>
#include <cmath>
#include <limits>

namespace khaoz::worlddata::map {

struct effective_support_storage {
    std::string snapshot;
    std::string digest;
    std::string owner;
    std::string surface;
    std::string space;
    std::string via;
    std::string via_surface;

    void retain(support_result& answer) {
        snapshot = answer.witness.snapshot_id;
        answer.witness.snapshot_id = snapshot;
        digest = answer.witness.scoped_digest;
        answer.witness.scoped_digest = digest;
        if (auto& face = answer.face; face) {
            owner = face->owner;
            face->owner = owner;
            surface = face->patch.surface_id;
            face->patch.surface_id = surface;
        }
        if (answer.space) {
            space = *answer.space;
            answer.space = space;
        }
        if (auto& via_record = answer.via; via_record) {
            via = via_record->id;
            via_record->id = via;
            via_surface = via_record->anchor.surface_id;
            via_record->anchor.surface_id = via_surface;
        }
    }
};

namespace {

constexpr std::int64_t world_frame_grid = 128;
constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
constexpr std::int32_t effective_policy = 2;

std::int16_t nearest_frame(exact_value value) noexcept {
    const auto index = std::nearbyint(value.to_single() / static_cast<float>(world_frame_grid));
    return static_cast<std::int16_t>(std::clamp(index, static_cast<float>(std::numeric_limits<std::int16_t>::min()),
                                                static_cast<float>(std::numeric_limits<std::int16_t>::max())));
}

float local(exact_value value, std::int16_t frame) {
    exact_value anchor;
    exact_value offset;
    require_annotation_exact(exact_value::make(frame * world_frame_grid, 1, anchor));
    require_annotation_exact(value.subtract(anchor, offset));
    return offset.to_single();
}

refusal unresolved(const effective_support_query& input, support_status status,
                   const std::optional<refusal>& capacity) noexcept {
    auto error = refusal(input.marker ? refusal_reason::marker_support_unresolved : refusal_reason::support_unresolved);
    if (input.marker)
        error.marker_id(input.id);
    else
        error.placement_id(input.id);
    error.support_status(static_cast<std::uint8_t>(status));
    if (capacity) {
        if (capacity->has(refusal_field::budget))
            error.budget(capacity->budget().view());
        if (capacity->has(refusal_field::actual_count))
            error.actual_count(capacity->actual_count());
        if (capacity->has(refusal_field::limit))
            error.limit(capacity->limit());
    }
    return error;
}

} // namespace

prefab_placement_binding world_support_request(const fp::FpScope& scope, prefab_placement_binding binding,
                                               const effective_transform& pose) {
    if (binding.reference_y)
        binding.reference_y =
            annotation_geometry(resource_pose(pose).height(scope, exact_annotation_value(*binding.reference_y)))
                .to_single();
    if (binding.search_below)
        binding.search_below = static_cast<float>(static_cast<double>(*binding.search_below) * pose.scale);
    if (binding.search_above)
        binding.search_above = static_cast<float>(static_cast<double>(*binding.search_above) * pose.scale);
    return binding;
}

effective_support sample_effective_support(const fp::FpScope&, exact_point point,
                                           const prefab_placement_binding& binding,
                                           const effective_support_query& input) {
    point.y = exact_annotation_value(binding.reference_y.value_or(0));
    const membership_frame frame{nearest_frame(point.x), nearest_frame(point.z)};
    const auto x = local(point.x, frame.x);
    const auto z = local(point.z, frame.z);
    std::optional<scene_acquisition_admission::workspace> workspace;
    if (input.admission && input.admission->shared())
        workspace.emplace(input.admission->shared()->begin());
    const acquisition_request request{{frame, {x - 2, z - 2}, {x + 2, z + 2}, {}, {}, roles, {}, input.limits},
                                      input.asset_hashes,
                                      effective_policy,
                                      effective_policy,
                                      workspace ? &*workspace : nullptr};
    if (input.admission)
        input.admission->before_scope(request.scope);
    const auto acquired = std::visit(
        [&](const auto& source) -> scoped_acquisition_result {
            auto session =
                source.open(request.scope,
                            {.scene_admission = input.admission ? input.admission->shared() : nullptr,
                             .payloads = input.admission ? input.admission->payloads() : surface_payload_observer{}});
            if (auto* error = std::get_if<refusal>(&session))
                return std::move(*error);
            if (std::holds_alternative<exact_status>(session))
                return refusal(refusal_reason::geometry_not_representable).operation("LocalScope");
            if (const auto* opened = std::get_if<std::unique_ptr<acquisition_source>>(&session))
                return acquire_effective(**opened, request, {source.snapshot_id(), source.root_sha256()},
                                         source.record_poses(), source.storeys());
            return refusal(refusal_reason::prefab_state_unreadable);
        },
        input.source);
    if (const auto* error = std::get_if<refusal>(&acquired))
        reject(*error);
    const auto* window = std::get_if<std::shared_ptr<const scoped_acquisition>>(&acquired);
    if (window == nullptr)
        reject(refusal(refusal_reason::prefab_state_unreadable));
    const membership_cold_view prepared((*window)->view());
    const auto surface = binding.kind == "Surface";
    const support_request support{{frame, x, point.y.to_single(), z},
                                  binding.surface_id,
                                  binding.space_id,
                                  {},
                                  surface ? 0 : binding.search_above.value_or(0),
                                  surface ? 0 : binding.search_below.value_or(0),
                                  {}};
    auto selected = select_support(prepared, support, surface, point);
    auto& answer = selected.result;
    if (answer.out_of_memory())
        reject(refusal(refusal_reason::out_of_memory));
    if (answer.status() != support_status::supported) {
        auto capacity = (*window)->capacity();
        if (!capacity && answer.status() == support_status::capacity_exceeded && answer.reason())
            capacity = answer.reason()->detail;
        reject(unresolved(input, answer.status(), capacity));
    }
    auto memory = std::make_shared<effective_support_storage>();
    memory->retain(answer);
    return {std::move(memory), std::move(answer)};
}

} // namespace khaoz::worlddata::map
