#include "world_description.hpp"

#include <algorithm>
#include <cstdint>
#include <memory>
#include <utility>
#include <vector>

namespace khaoz::worlddata::tiles {
namespace {

struct description_rows {
    std::vector<region_coord> resident, unloaded;
    world_description description{};

    description_rows() = default;
    description_rows(const description_rows&) = delete;
    description_rows& operator=(const description_rows&) = delete;
};

void sort_by_z_then_x(std::vector<region_coord>& regions) {
    std::ranges::sort(regions, {}, [](region_coord region) { return std::pair(region.rz, region.rx); });
}

} // namespace

std::shared_ptr<const world_description> build_world_description(const product_view& view, std::uint64_t generation) {
    const auto built = std::make_shared<description_rows>();
    built->resident.assign(view.order.begin(), view.order.end());
    // A resident that came from a file keeps its source block, so only the membership tells who is unloaded.
    for (const auto& [key, fields] : view.state->regions)
        if (fields.membership == KHAOZ_TILES_UNLOADED)
            built->unloaded.push_back({key.x, key.z});
    sort_by_z_then_x(built->resident);
    sort_by_z_then_x(built->unloaded);
    built->description = {generation, view.geometry.plane_count, view.geometry.tile_size, built->resident,
                          built->unloaded};
    return {built, &built->description};
}

} // namespace khaoz::worlddata::tiles
