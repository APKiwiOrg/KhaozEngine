#include "map_window_plants.hpp"

#include "map_plant_columns.hpp"
#include "map_window_product.hpp"

#include "worlddata/map/folder_scene_source.hpp"
#include "worlddata/map/scene_acquisition.hpp"
#include "worlddata/map/scene_foliage_kernel.hpp"
#include "worlddata/map/scene_foliage_window.hpp"
#include "worlddata/map/scene_plant_chunk.hpp"
#include "worlddata/map/scoped_scene.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <iterator>
#include <optional>
#include <sstream>
#include <string_view>
#include <variant>

namespace khaoz::worlddata::map::test_folder {
namespace {

template <typename... Parts> std::string joined(const Parts&... parts) {
    std::ostringstream out;
    out << std::hexfloat;
    ((out << parts << ' '), ...);
    return out.str();
}

std::string ending(std::string_view step, int status, const std::optional<refusal>& detail) {
    return joined(step, status, detail ? whole_text(*detail) : std::string("without a reason"));
}

} // namespace

grown_plants plants_of(const scene_manifest& manifest, const std::shared_ptr<const scene_source>& source,
                       const scene_scope& scope) {
    grown_plants result;
    const auto planned = plan_scene_foliage(manifest, source, scope);
    if (const auto* failed = std::get_if<scene_foliage_window_failure>(&planned)) {
        result.plants.push_back(ending("plan", static_cast<int>(failed->status), failed->detail));
        return result;
    }
    const auto& plan = std::get<scene_foliage_window>(planned);
    result.owner_candidates = plan.owner_candidates;
    for (const auto owner : plan.owners)
        result.needs.push_back(joined("owner", owner.kind, owner.id));
    for (const auto& seat : plan.seats)
        result.needs.push_back(joined("seat", seat.frame.x, seat.frame.z, seat.minimum.x, seat.minimum.z));
    const auto acquired = acquire_scene(manifest, source, plan.dependency_scope, {},
                                        scene_acquisition_foliage{plan.demand(), plan.chunks});
    if (!acquired.scene) {
        result.plants.push_back(ending("scene", static_cast<int>(acquired.status), acquired.detail));
        return result;
    }
    if (const auto* folder = dynamic_cast<const folder_scene_source*>(source.get())) {
        folder->end_reading();
        if (const auto* failed = folder->ended()) {
            result.plants.push_back(ending("end", static_cast<int>(failed->status), failed->detail));
            return result;
        }
    }
    for (const auto& row : acquired.witness.present)
        result.needs.push_back(joined("has", row.kind, row.id));
    std::ranges::sort(result.needs);
    const auto& scene = *acquired.scene;
    const auto built = build_scene_foliage_kernel(plan, scene.product_owner(), scene.foliage_owner(), {});
    if (const auto* failed = std::get_if<scene_foliage_window_failure>(&built)) {
        result.plants.push_back(ending("kernel", static_cast<int>(failed->status), failed->detail));
        return result;
    }
    const auto& kernel = *std::get<std::shared_ptr<const scene_foliage_kernel>>(built);
    for (const auto& chunk : plan.chunks) {
        const auto batch = generate_scene_plant_chunk(kernel, chunk.layer_id, chunk.key);
        result.plants.push_back(joined("chunk", chunk.layer_id, chunk.key.x, chunk.key.z,
                                       static_cast<int>(batch.status), batch.columns.xs.size(),
                                       map_plant_columns::column_digest(batch.status, batch.columns)));
        for (const auto& support : batch.columns.supports)
            result.plants.back().append(" on ").append(support);
        ++result.chunks;
        result.complete += batch.status == plant_status::complete ? 1 : 0;
        result.grown += batch.columns.xs.size();
        result.clearance_candidates +=
            static_cast<std::size_t>(batch.work.rule_candidates + batch.work.mask_candidates);
    }
    return result;
}

} // namespace khaoz::worlddata::map::test_folder
