#include "placement_roofs.hpp"

#include "filled.hpp"
#include "map_text.hpp"
#include "membership_byte_sizes.hpp"
#include "refusal_error.hpp"

#include <algorithm>
#include <limits>
#include <new>
#include <numeric>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

constexpr std::size_t roof_view_bytes = 512;
static_assert(!membership_byte_sizes::release_container_layout || sizeof(map_effective_view) <= roof_view_bytes);

} // namespace

std::optional<std::size_t> placement_roof_product::index(std::string_view placement) const noexcept {
    const auto found =
        std::ranges::lower_bound(ordered_ids, placement, ordinal_less{}, [&](std::size_t rank) { return ids[rank]; });
    if (found == ordered_ids.end() || ids[*found] != placement)
        return std::nullopt;
    return *found;
}

std::variant<placement_roof_product, roof_prepare_result>
prepare_placement_roofs(const scene_acquisition_result& scene, roof_scene_limits limits, bool complete_policy,
                        scene_acquisition_admission* shared) noexcept try {
    if (!scene.scene)
        return roof_prepare_result{{roof_prepare_status::invalid}, {}, {}, {}};
    std::optional<scene_acquisition_admission::workspace> workspace;
    std::uint64_t occupied = 0;
    if (shared) {
        workspace.emplace(shared->begin());
        workspace->reserve(roof_view_bytes);
        const auto usage = shared->counts();
        occupied = usage.retained_bytes + usage.transient_bytes;
        limits.prepared_bytes = static_cast<std::uint64_t>(shared->limits().demand.prepared_bytes) - occupied;
    }
    auto view = std::make_unique<const map_effective_view>(scene.scene->surface_view());
    const auto intent = scene.scene->product().roofs().intent;
    auto answer = roof_evaluation_buffer::prepare(
        {*view, intent, limits, scene.witness.complete_for_scope, scene.witness.whole_world_complete, shared},
        complete_policy);
    if (!answer.buffer) {
        if (workspace && answer.capacity && answer.capacity->limit == roof_capacity_limit::prepared_bytes) {
            auto& capacity = *answer.capacity;
            workspace->reserve(capacity.used);
            capacity.allowance += occupied;
            capacity.used += occupied;
            capacity.demand += std::min(occupied, std::numeric_limits<std::uint64_t>::max() - capacity.demand);
        }
        return answer;
    }
    const auto& counts = filled(answer.counts);
    if (workspace) {
        workspace->reserve(counts.peak_bytes);
        workspace->keep(roof_view_bytes + counts.retained_bytes);
        workspace->reserve(intent.roofs.size() * (sizeof(std::string_view) + sizeof(std::size_t)));
    }
    std::vector<std::string_view> ids;
    ids.reserve(intent.roofs.size());
    for (const auto& roof : intent.roofs)
        ids.push_back(roof.id);
    std::vector<std::size_t> ordered(ids.size());
    std::iota(ordered.begin(), ordered.end(), std::size_t{0});
    std::ranges::sort(ordered, ordinal_less{}, [&](std::size_t rank) { return ids[rank]; });
    auto ownership = workspace ? workspace->publish(workspace->bytes()) : nullptr;
    return placement_roof_product{std::move(ownership), scene.scene,        std::move(view), std::move(*answer.buffer),
                                  std::move(ids),       std::move(ordered), counts};
} catch (const std::bad_alloc&) {
    return roof_prepare_result{
        {roof_prepare_status::capacity_exceeded, space_refusal{refusal_reason::out_of_memory}}, {}, {}, {}};
} catch (const std::length_error&) {
    return roof_prepare_result{{roof_prepare_status::capacity_exceeded}, {}, {}, {}};
} catch (const refusal_error& error) {
    return roof_prepare_result{{roof_prepare_status::capacity_exceeded},
                               {},
                               {},
                               roof_capacity{roof_capacity_limit::prepared_bytes,
                                             static_cast<std::uint64_t>(error.detail.actual_count()),
                                             static_cast<std::uint64_t>(error.detail.limit())}};
}

} // namespace khaoz::worlddata::map
