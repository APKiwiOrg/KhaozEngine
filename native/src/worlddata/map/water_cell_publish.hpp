#pragma once

#include "water_cell_leaf.hpp"
#include "water_cell_storage.hpp"

namespace khaoz::worlddata::map {

struct water_cell_publication {
    water_cell_address address;
    water_geometry::bounds extent;
    std::string_view policy;
    water_cell_storage& storage;
    scene_acquisition_admission::workspace& scope;
};

struct water_cell_sink {
    void* owner;
    void (*accept)(void*, water_resource_cell&&);
};

void publish_water_cell(const fp::FpScope& fp, const water_body_geometry& body,
                        const water_cell_publication& publication, water_pair_budget& pairs, std::uint32_t& vertices,
                        scene_acquisition_admission::workspace& preparation, water_cell_sink sink);

} // namespace khaoz::worlddata::map
