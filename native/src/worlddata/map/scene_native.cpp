#include "scene_native.hpp"

#include "answer_errors.hpp"
#include "map_text.hpp"
#include "scene_dependency_store.hpp"
#include "scene_metadata_bytes.hpp"
#include "surface_ranges.hpp"
#include "surface_scope.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <limits>
#include <map>
#include <set>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

constexpr double frame_grid = 128;
constexpr std::array native_roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};

std::int16_t nearest(float world) noexcept {
    constexpr auto minimum = static_cast<float>(std::numeric_limits<std::int16_t>::min());
    constexpr auto maximum = static_cast<float>(std::numeric_limits<std::int16_t>::max());
    return static_cast<std::int16_t>(
        std::clamp(std::nearbyint(world / static_cast<float>(frame_grid)), minimum, maximum));
}

space_scope key_scope(patch_key_view key, const ground_frame& lattice, const space_query_limits& limits) {
    constexpr auto first = std::numeric_limits<std::int64_t>::min() / slot_cells_per_side;
    constexpr auto last = std::numeric_limits<std::int64_t>::max() / slot_cells_per_side;
    if (key.slot_x < first || key.slot_z < first || key.slot_x >= last || key.slot_z >= last)
        throw not_exact(exact_status::overflow);
    membership_rect rect;
    require(world_of({key.slot_x * slot_cells_per_side, key.slot_z * slot_cells_per_side,
                      (key.slot_x + 1) * slot_cells_per_side, (key.slot_z + 1) * slot_cells_per_side},
                     lattice, rect));
    const fp::FpScope fp;
    const auto min_x = rect.minimum.x.to_double(fp);
    const auto min_z = rect.minimum.z.to_double(fp);
    const membership_frame frame{nearest(static_cast<float>(min_x)), nearest(static_cast<float>(min_z))};
    const double ax = frame.x * frame_grid, az = frame.z * frame_grid;
    return {
        frame,
        {static_cast<float>(min_x - ax), static_cast<float>(min_z - az)},
        {static_cast<float>(rect.maximum.x.to_double(fp) - ax), static_cast<float>(rect.maximum.z.to_double(fp) - az)},
        {},
        {},
        native_roles,
        {},
        limits};
}

scoped_acquisition_result acquire_key(const std::shared_ptr<const map_lease>& lease, const map_surface& surface,
                                      const space_scope& scope, scene_acquisition_admission* shared,
                                      scene_acquisition_admission::workspace* workspace,
                                      surface_payload_observer payloads) {
    const auto row = static_cast<std::size_t>(&surface - lease->picture().surfaces.data());
    const auto rows = std::span(&row, 1);
    // Scene admission looks up only the selected descriptor before entering discovery.
    auto opened = surface_session::open(map_lease::of(lease), scope, {{}, rows, false, shared, payloads});
    if (auto* failure = std::get_if<refusal>(&opened))
        return std::move(*failure);
    return scoped_acquisition::acquire(*std::get<std::unique_ptr<surface_session>>(opened),
                                       {.scope = scope, .scene_workspace = workspace});
}

scene_native_failure failure_of(const scoped_acquisition& acquired) noexcept {
    const auto& view = acquired.view();
    if (view.status == space_acquire_status::capacity_exceeded)
        return {scene_native_status::capacity_exceeded, acquired.capacity()};
    if (view.status == space_acquire_status::not_representable)
        return {scene_native_status::not_representable, {}};
    if (std::ranges::find(view.unavailable, surface_patch_status::corrupt, &space_unavailable::status) !=
        view.unavailable.end())
        return {scene_native_status::corrupt, {}};
    if (std::ranges::find(view.unavailable, surface_patch_status::missing, &space_unavailable::status) !=
        view.unavailable.end())
        return {scene_native_status::missing, {}};
    return {scene_native_status::incomplete, {}};
}

} // namespace

scene_native_result acquire_scene_native(map_lease lease, std::span<const patch_key_view> needed,
                                         const scene_native_limits& limits, scene_native_work& work,
                                         scene_acquisition_admission* shared,
                                         scene_acquisition_admission::workspace* workspace,
                                         scene_dependency_store* dependencies) noexcept {
    using reason = refusal_reason;
    try {
        if (workspace)
            workspace->reserve(128);
        const auto profile = scene_query_key(limits.query);
        if (dependencies)
            dependencies->begin_native_pass();
        std::vector keys(needed.begin(), needed.end());
        std::ranges::sort(keys, surface_detail::key_less{});
        keys.erase(std::unique(keys.begin(), keys.end()), keys.end());
        std::map<patch_key_view, scene_native_patch, surface_detail::key_less> present;
        std::set<std::string_view, ordinal_less> descriptors;
        scene_native_input result{std::make_shared<const map_lease>(std::move(lease)), {}, {}};
        for (const auto key : keys) {
            if (present.contains(key))
                continue;
            const auto* surface = result.lease->surface(key.surface_id);
            if (!surface)
                return refusal(reason::reference_missing).surface_id(key.surface_id).field_path("Surface");
            const auto scope = key_scope(key, surface->ground.frame, limits.query);
            if (auto failure = check_scope(scope))
                return std::move(*failure);
            const auto first_scope = !dependencies || !dependencies->admitted(key, profile);
            if (first_scope && work.patch_scopes >= limits.patch_scopes) {
                return scene_native_failure{scene_native_status::capacity_exceeded,
                                            refusal(reason::work_capacity_exceeded)
                                                .budget("MaxPatchScopes")
                                                .actual_count(static_cast<std::int64_t>(work.patch_scopes) + 1)
                                                .limit(limits.patch_scopes)};
            }
            if (first_scope) {
                if (shared)
                    shared->before_scope();
                ++work.patch_scopes;
                if (dependencies)
                    dependencies->admit(key, profile);
            }
            std::optional<scene_acquisition_admission::workspace> query;
            if (shared)
                query.emplace(shared->begin());
            auto kept = dependencies && query ? dependencies->borrow_query(key, profile, *query) : nullptr;
            std::optional<scene_dependency_store::payload_capture> payloads;
            if (!kept) {
                ++work.queries_opened;
                if (dependencies) {
                    dependencies->forget_cached_resolution();
                    payloads.emplace(*dependencies);
                }
                auto answer = acquire_key(result.lease, *surface, scope, shared, query ? &*query : nullptr,
                                          payloads ? payloads->observer() : surface_payload_observer{});
                if (auto* failure = std::get_if<refusal>(&answer))
                    return std::move(*failure);
                kept = std::get<std::shared_ptr<const scoped_acquisition>>(std::move(answer));
                if (kept->view().status != space_acquire_status::complete)
                    return failure_of(*kept);
            }
            if (dependencies)
                dependencies->record_query(key);
            const auto& window = *kept;
            const auto& root = *result.lease->picture().root;
            std::optional<std::vector<std::shared_ptr<const scene_acquisition_admission::retention>>> cached_patches;
            if (payloads && query) {
                std::size_t count = 0;
                bool can_keep = true;
                for (const auto& read : window.view().reads) {
                    if (read.status != surface_patch_status::present || scene_patch_is_embedded(root, *read.payload))
                        continue;
                    const auto prior = present.find(read.key);
                    can_keep &= prior == present.end() || prior->second.payload.get() == read.payload;
                    ++count;
                }
                if (can_keep) {
                    cached_patches.emplace();
                    query->reserve(16 * count);
                    cached_patches->reserve(count);
                }
            }
            for (const auto& descriptor : window.view().surfaces) {
                const auto* pinned = result.lease->surface(descriptor.ground.id);
                if (descriptors.insert(pinned->ground.id).second) {
                    if (workspace)
                        workspace->reserve(256U +
                                           (descriptor.indoor ? 8U * descriptor.indoor->domain_tags.size() : 0U));
                    result.surfaces.push_back(pinned);
                }
            }
            for (const auto& read : window.view().reads) {
                if (read.status != surface_patch_status::present)
                    continue;
                if (const auto prior = present.find(read.key); prior != present.end()) {
                    if (cached_patches && prior->second.ownership)
                        cached_patches->push_back(prior->second.ownership);
                    continue;
                }
                if (workspace)
                    workspace->reserve(64);
                auto patch = window.patch_owner(read.key);
                const auto retained_key = patch->data().key;
                auto hold = shared ? shared->retain_patch(root, *patch) : scene_acquisition_admission::patch_hold{};
                result.retained_payload_bytes += hold.charged_bytes;
                if (cached_patches && hold.ownership)
                    cached_patches->push_back(hold.ownership);
                present.emplace(retained_key, scene_native_patch{std::move(hold.ownership), std::move(patch),
                                                                 std::string(read.digest)});
            }
            if (dependencies && payloads)
                dependencies->remember_query(key, profile, kept, kept->retained_bytes(), *payloads,
                                             std::move(cached_patches));
        }
        result.patches.reserve(present.size());
        for (auto& [key, patch] : present)
            result.patches.push_back(std::move(patch));
        return result;
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const refusal_error& error) {
        return error.detail;
    } catch (const not_exact&) {
        return scene_native_failure{scene_native_status::not_representable, {}};
    } catch (...) {
        return refusal(reason::out_of_memory);
    }
}

} // namespace khaoz::worlddata::map
