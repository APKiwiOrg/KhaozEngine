#include "placement_roofs.hpp"

#include "filled.hpp"
#include "map_text.hpp"

#include <algorithm>
#include <new>
#include <numeric>
#include <stdexcept>

namespace khaoz::worlddata::map {

std::optional<std::size_t> placement_roof_product::index(std::string_view placement) const noexcept {
    const auto found =
        std::ranges::lower_bound(ordered_ids, placement, ordinal_less{}, [&](std::size_t rank) { return ids[rank]; });
    if (found == ordered_ids.end() || ids[*found] != placement)
        return std::nullopt;
    return *found;
}

std::variant<placement_roof_product, roof_prepare_result> prepare_placement_roofs(const scene_acquisition_result& scene,
                                                                                  roof_scene_limits limits,
                                                                                  bool complete_policy) noexcept try {
    if (!scene.scene)
        return roof_prepare_result{{roof_prepare_status::invalid}, {}, {}, {}};
    auto view = std::make_unique<const map_effective_view>(scene.scene->surface_view());
    const auto intent = scene.scene->product().roofs().intent;
    auto answer = roof_evaluation_buffer::prepare(
        {*view, intent, limits, scene.witness.complete_for_scope, scene.witness.whole_world_complete}, complete_policy);
    if (!answer.buffer)
        return answer;
    std::vector<std::string_view> ids;
    ids.reserve(intent.roofs.size());
    for (const auto& roof : intent.roofs)
        ids.push_back(roof.id);
    std::vector<std::size_t> ordered(ids.size());
    std::iota(ordered.begin(), ordered.end(), std::size_t{0});
    std::ranges::sort(ordered, ordinal_less{}, [&](std::size_t rank) { return ids[rank]; });
    return placement_roof_product{scene.scene,    std::move(view),    std::move(filled(answer.buffer)),
                                  std::move(ids), std::move(ordered), filled(answer.counts)};
} catch (const std::bad_alloc&) {
    return roof_prepare_result{
        {roof_prepare_status::capacity_exceeded, space_refusal{refusal_reason::out_of_memory}}, {}, {}, {}};
} catch (const std::length_error&) {
    return roof_prepare_result{{roof_prepare_status::capacity_exceeded}, {}, {}, {}};
}

} // namespace khaoz::worlddata::map
