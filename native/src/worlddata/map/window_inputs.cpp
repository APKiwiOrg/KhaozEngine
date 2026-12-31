#include "window_inputs.hpp"

#include <algorithm>
#include <array>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

scene_acquisition_limits ledger_limits(const scene_generation* generation, scene_acquisition_limits limits) {
    const auto foliage = limits.demand.foliage.value_or(scene_foliage_limits{});
    const std::array<std::int64_t, 9> ceilings{
        limits.patch_scopes,          limits.prepared_faces, limits.demand.selected_resources,
        limits.demand.prepared_bytes, foliage.source_bytes,  foliage.chunks,
        foliage.placements,           foliage.patches,       foliage.paint_targets};
    if (generation == nullptr || std::ranges::any_of(ceilings, [](std::int64_t ceiling) { return ceiling < 0; }))
        throw window_refused(window_status::invalid,
                             refusal(refusal_reason::value_outside_range).operation("SceneAcquisition"));
    if (limits.demand.foliage)
        limits.paint_targets = foliage.paint_targets;
    return limits;
}

} // namespace

window_status window_status_of(scene_status status) noexcept {
    switch (status) {
    case scene_status::ready:
        return window_status::complete;
    case scene_status::invalid:
        return window_status::invalid;
    case scene_status::incomplete:
        return window_status::incomplete;
    case scene_status::missing:
        return window_status::missing;
    case scene_status::corrupt:
        return window_status::corrupt;
    case scene_status::stale:
        return window_status::stale;
    case scene_status::not_representable:
        return window_status::not_representable;
    case scene_status::capacity_exceeded:
        return window_status::capacity_exceeded;
    case scene_status::out_of_memory:
        return window_status::out_of_memory;
    }
    return window_status::invalid;
}

window_status window_status_of(scoped_scene_status status) noexcept {
    switch (status) {
    case scoped_scene_status::complete_for_scope:
    case scoped_scene_status::whole_world_complete:
        return window_status::complete;
    case scoped_scene_status::incomplete:
        return window_status::incomplete;
    case scoped_scene_status::missing:
        return window_status::missing;
    case scoped_scene_status::corrupt:
        return window_status::corrupt;
    case scoped_scene_status::stale:
        return window_status::stale;
    case scoped_scene_status::capacity_exceeded:
        return window_status::capacity_exceeded;
    case scoped_scene_status::not_representable:
        return window_status::not_representable;
    case scoped_scene_status::invalid:
        return window_status::invalid;
    case scoped_scene_status::out_of_memory:
        return window_status::out_of_memory;
    }
    return window_status::invalid;
}

window_refused::window_refused(window_status answer, std::optional<refusal> cause,
                               std::optional<refusal> exceeded) noexcept
    : status(answer), detail(std::move(cause)), capacity(std::move(exceeded)) {}

window_refused::window_refused(window_status answer, const std::optional<refusal>& cause) noexcept
    : window_refused(answer, cause, answer == window_status::capacity_exceeded ? cause : std::nullopt) {}

window_inputs::window_inputs(const open_map& map, std::shared_ptr<const scene_generation> generation,
                             const scene_scope& scope, const scene_acquisition_limits& limits)
    : manifest_(map), generation_(std::move(generation)), scope_(scope),
      roles_(scope.surfaces.roles.begin(), scope.surfaces.roles.end()),
      ledger_(ledger_limits(generation_.get(), limits)) {
    scope_.surfaces.roles = roles_;
    if (!scope.surfaces.space_ids)
        return;
    spaces_.assign(scope.surfaces.space_ids->begin(), scope.surfaces.space_ids->end());
    space_names_.assign(spaces_.begin(), spaces_.end());
    scope_.surfaces.space_ids = space_names_;
}

void window_inputs::acquire_window_scene() {
    if (scene_.scene)
        return;
    scene_ = acquire_scene(manifest_, generation_, scope_, ledger_.limits(), {}, &ledger_);
    if (!scene_.scene)
        throw window_refused(window_status_of(scene_.status), scene_.detail, scene_.capacity);
}

std::uint64_t window_inputs::held() const {
    const auto counts = ledger_.counts();
    return counts.retained_bytes + counts.transient_bytes;
}

} // namespace khaoz::worlddata::map
